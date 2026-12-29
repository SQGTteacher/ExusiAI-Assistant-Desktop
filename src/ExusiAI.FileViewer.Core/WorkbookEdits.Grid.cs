using System.Collections.Immutable;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace ExusiAI.FileViewer.Core;

public sealed partial class WorkbookEdits
{
    public sealed record Appearance(bool? Bold = null, int? Size = null, string? Ink = null, string? Fill = null,
        string? Family = null, string? Align = null, bool? Border = null);
    private readonly Dictionary<string, string> guards = new();
    private readonly Dictionary<string, ImmutableHashSet<Region>> merged = new();
    private readonly Dictionary<string, int[]> inheritedColumns = new();
    private readonly Dictionary<(string, long), int> inheritedRows = new();
    private int EffectiveStyle(string sheet, string address)
    {
        if (styleIds.TryGetValue((sheet, address), out var id)) return id;
        var pos = Parse(address);
        return inheritedRows.TryGetValue((sheet, pos.Row), out id) ? id : inheritedColumns[sheet][pos.Column];
    }

    private readonly Dictionary<(string, string), int> styleIds = new();
    private readonly List<Snapshot> undo = new();
    private readonly Stack<Snapshot> redo = new();

    private static TableCellAddress Parse(string address)
    {
        if (!TableCellAddress.TryParse(address, out var a) || a.Row is < 1 or > 1048576 ||
            a.Column is < 1 or > 16384) throw new InvalidDataException("地址超出 XLSX 范围。");
        return a;
    }

    public Cell Get(string sheet, string address)
    {
        var pos = Parse(address);
        address = pos.ToString();
        var key = (sheet, address);
        var cell = changes.GetValueOrDefault(key) ?? originals.GetValueOrDefault(key)
            ?? new Cell(address, "", false, guards[sheet]);
        if (Active(sheet).Any(r => pos.Row >= r.Start.Row && pos.Row <= r.End.Row &&
            pos.Column >= r.Start.Column && pos.Column <= r.End.Column && pos != r.Start))
            return cell with { Locked = "合并单元格非首格" };
        return cell;
    }

    private void Apply(string sheet, IEnumerable<Cell> edits, bool formulaEdit = false)
    {
        var result = changes;
        foreach (var cell in edits)
        {
            var key = (sheet, cell.Address);
            var current = Get(sheet, cell.Address);
            if (current.Locked.Length > 0 && !(formulaEdit && current.Locked == "公式")) throw new InvalidOperationException($"{cell.Address}：{current.Locked}");
            if (cell == current) continue;
            var original = originals.GetValueOrDefault(key) ?? new Cell(cell.Address, "", false, "");
            result = cell == original ? result.Remove(key) : result.SetItem(key, cell);
        }
        if (ReferenceEquals(result, changes)) return;
        if (originals.Count + result.Keys.Count(k => !originals.ContainsKey(k)) > 100000 || result.Values.Sum(c => (long)c.Value.Length) > 8000000)
            throw new InvalidDataException("编辑内容超过上限。");
        Remember();
        changes = result;
        results.Clear();
    }

    private void Remember()
    {
        undo.Add(new(changes, sizes, regions));
        if (undo.Count > 30) undo.RemoveAt(0);
        redo.Clear();
    }

    public void Undo()
    {
        if (undo.Count == 0) return;
        redo.Push(new(changes, sizes, regions));
        (changes, sizes, regions) = undo[^1];
        undo.RemoveAt(undo.Count - 1);
        results.Clear();
    }

    public void Redo()
    {
        if (!redo.TryPop(out var state)) return;
        undo.Add(new(changes, sizes, regions));
        (changes, sizes, regions) = state;
        results.Clear();
    }

    public static bool IsNumber(string value) => value.Length <= 16 && value.Count(char.IsAsciiDigit) <= 15 &&
        !ZeroPadded(value.AsSpan()) &&
        decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out _);

    private static bool ZeroPadded(ReadOnlySpan<char> text)
    {
        if (!text.IsEmpty && text[0] is '+' or '-') text = text[1..];
        return text.Length > 1 && text[0] == '0' && char.IsAsciiDigit(text[1]);
    }

    public async Task PasteAsync(string sheet, string address, string text)
    {
        if (text.Length > 4000000) throw new InvalidDataException("剪贴板内容过大。");
        var start = Parse(address);
        using var reader = new StringReader(text);
        var parser = new CsvRecordParser(reader, '\t', 16384, 32767, strict: true);
        var edits = new List<Cell>();
        long row = start.Row;
        while (await parser.ReadRecordAsync(default) is { } fields)
        {
            var col = start.Column;
            foreach (var field in fields)
            {
                if (edits.Count >= 50000) throw new InvalidDataException("一次最多粘贴 5 万格。");
                XmlConvert.VerifyXmlChars(field);
                var cell = Get(sheet, new TableCellAddress(row, col++).ToString());
                edits.Add(cell with { Value = field, Numeric = IsNumber(field) });
            }
            row++;
        }
        Apply(sheet, edits);
    }

    public void Format(string sheet, IEnumerable<string> addresses, Appearance patch)
    {
        if (!parts.ContainsKey("xl/styles.xml")) throw new InvalidDataException("工作簿没有可用样式表。");
        Apply(sheet, addresses.Select(address =>
        {
            var cell = Get(sheet, address);
            var old = cell.Style;
            return cell with { Style = new Appearance(patch.Bold ?? old?.Bold, patch.Size ?? old?.Size,
                patch.Ink ?? old?.Ink, patch.Fill ?? old?.Fill, patch.Family ?? old?.Family,
                patch.Align ?? old?.Align, patch.Border ?? old?.Border) };
        }));
    }

    public Appearance Look(string sheet, string address)
    {
        var patch = Get(sheet, address).Style;
        var root = parts.GetValueOrDefault("xl/styles.xml")?.Root;
        var xf = root?.Element(Ns + "cellXfs")?.Elements(Ns + "xf").ElementAtOrDefault(EffectiveStyle(sheet, address));
        var font = root?.Element(Ns + "fonts")?.Elements(Ns + "font").ElementAtOrDefault((int?)xf?.Attribute("fontId") ?? 0);
        var fill = root?.Element(Ns + "fills")?.Elements(Ns + "fill").ElementAtOrDefault((int?)xf?.Attribute("fillId") ?? 0);
        var border = root?.Element(Ns + "borders")?.Elements(Ns + "border").ElementAtOrDefault((int?)xf?.Attribute("borderId") ?? 0);
        var bold = font?.Element(Ns + "b");
        int.TryParse((string?)font?.Element(Ns + "sz")?.Attribute("val"), out var size);
        return new(patch?.Bold ?? (bold != null && (string?)bold.Attribute("val") is not ("0" or "false")),
            patch?.Size ?? (size is >= 6 and <= 72 ? size : 11),
            patch?.Ink ?? (string?)font?.Element(Ns + "color")?.Attribute("rgb"),
            patch?.Fill ?? (string?)fill?.Element(Ns + "patternFill")?.Element(Ns + "fgColor")?.Attribute("rgb"),
            patch?.Family ?? (string?)font?.Element(Ns + "name")?.Attribute("val"),
            patch?.Align ?? (string?)xf?.Element(Ns + "alignment")?.Attribute("horizontal"),
            patch?.Border ?? border?.Elements().Any(e => e.Attribute("style") != null));
    }

    private static int AddStyle(XElement root, int id, Appearance patch)
    {
        int Add(string group, XElement element)
        {
            var parent = root.Element(Ns + group)!;
            int index = 0;
            foreach (var child in parent.Elements(element.Name))
            {
                if (XNode.DeepEquals(child, element)) return index;
                index++;
            }
            if (index >= (group == "fonts" ? 512 : 64000)) throw new InvalidDataException("样式数量超过上限。");
            parent.Add(element);
            parent.SetAttributeValue("count", index + 1);
            return index;
        }
        var xf = new XElement(root.Element(Ns + "cellXfs")!.Elements(Ns + "xf").ElementAt(id));
        if (patch.Bold != null || patch.Size != null || patch.Ink != null || patch.Family != null)
        {
            var font = new XElement(root.Element(Ns + "fonts")!.Elements(Ns + "font").ElementAt((int?)xf.Attribute("fontId") ?? 0));
            void Set(string name, string attribute, object? value)
            {
                if (value == null) return;
                var tag = font.Element(Ns + name);
                if (tag == null) font.Add(tag = new XElement(Ns + name));
                tag.ReplaceAttributes(new XAttribute(attribute, value));
            }
            if (patch.Family != null)
            {
                font.Elements(Ns + "scheme").Remove();
                Set("name", "val", patch.Family);
            }
            Set("b", "val", patch.Bold);
            Set("sz", "val", patch.Size);
            Set("color", "rgb", patch.Ink);
            xf.SetAttributeValue("fontId", Add("fonts", font));
            xf.SetAttributeValue("applyFont", 1);
        }
        if (patch.Fill != null)
        {
            var fill = new XElement(Ns + "fill", new XElement(Ns + "patternFill", new XAttribute("patternType", "solid"),
                new XElement(Ns + "fgColor", new XAttribute("rgb", patch.Fill))));
            xf.SetAttributeValue("fillId", Add("fills", fill));
            xf.SetAttributeValue("applyFill", 1);
        }
        if (patch.Align != null)
        {
            var alignment = xf.Element(Ns + "alignment");
            if (alignment == null) xf.AddFirst(alignment = new XElement(Ns + "alignment"));
            alignment.SetAttributeValue("horizontal", patch.Align);
            xf.SetAttributeValue("applyAlignment", 1);
        }
        if (patch.Border is bool enabled)
        {
            var borders = root.Element(Ns + "borders");
            if (borders == null)
            {
                borders = new XElement(Ns + "borders", new XAttribute("count", 1), new XElement(Ns + "border"));
                (root.Element(Ns + "cellStyleXfs") ?? root.Element(Ns + "cellXfs")!).AddBeforeSelf(borders);
            }
            var old = borders.Elements(Ns + "border").ElementAtOrDefault((int?)xf.Attribute("borderId") ?? 0);
            var border = old == null ? new XElement(Ns + "border") : new XElement(old);
            string[] order = ["left", "right", "top", "bottom", "diagonal", "vertical", "horizontal"];
            foreach (var edge in order.Take(4))
            {
                var side = border.Element(Ns + edge);
                if (side == null)
                {
                    side = new XElement(Ns + edge);
                    var next = border.Elements().FirstOrDefault(x => Array.IndexOf(order, x.Name.LocalName) > Array.IndexOf(order, edge));
                    if (next == null) border.Add(side);
                    else next.AddBeforeSelf(side);
                }
                side.RemoveNodes();
                side.SetAttributeValue("style", enabled ? "thin" : null);
            }
            xf.SetAttributeValue("borderId", Add("borders", border));
            xf.SetAttributeValue("applyBorder", 1);
        }
        return Add("cellXfs", xf);
    }

    private static void InsertMissing(XDocument doc, Dictionary<string, XElement> map, IEnumerable<string> addresses)
    {
        var missing = addresses.Where(a => !map.ContainsKey(a)).Select(Parse).ToArray();
        if (missing.Length == 0) return;
        var data = doc.Root!.Element(Ns + "sheetData")!;
        var rows = data.Elements(Ns + "row").ToDictionary(r => (long?)r.Attribute("r") ??
            Parse((string)r.Element(Ns + "c")!.Attribute("r")!).Row);
        foreach (var group in missing.GroupBy(a => a.Row))
        {
            if (!rows.TryGetValue(group.Key, out var row))
                rows[group.Key] = row = new XElement(Ns + "row", new XAttribute("r", group.Key));
            row.Attribute("spans")?.Remove();
            var cells = row.Elements(Ns + "c").ToList();
            foreach (var address in group)
            {
                var cell = new XElement(Ns + "c", new XAttribute("r", address));
                map[address.ToString()] = cell;
                cells.Add(cell);
            }
            row.Elements(Ns + "c").Remove();
            row.AddFirst(cells.OrderBy(c => Parse((string)c.Attribute("r")!).Column));
            foreach (var cell in row.Elements(Ns + "c")) map[(string)cell.Attribute("r")!] = cell;
        }
        data.Elements(Ns + "row").Remove();
        data.AddFirst(rows.OrderBy(p => p.Key).Select(p => p.Value));
        var dimension = doc.Root.Element(Ns + "dimension");
        if (dimension == null) return;
        var positions = map.Keys.Select(Parse).Concat(((string)dimension.Attribute("ref")!).Split(':').Select(Parse)).ToArray();
        var first = new TableCellAddress(positions.Min(a => a.Row), positions.Min(a => a.Column));
        var last = new TableCellAddress(positions.Max(a => a.Row), positions.Max(a => a.Column));
        dimension.SetAttributeValue("ref", $"{first}:{last}");
    }
}
