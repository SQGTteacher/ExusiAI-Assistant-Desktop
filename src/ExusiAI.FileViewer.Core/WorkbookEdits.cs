using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace ExusiAI.FileViewer.Core;

public sealed partial class WorkbookEdits
{
    // SpreadsheetML escapes are distinct from XML entities. Decode once only:
    // _x005F_x0041_ represents the literal string _x0041_, not the letter A.
    internal static string DecodeText(string text) => !text.Contains("_x", StringComparison.Ordinal) ? text :
        System.Text.RegularExpressions.Regex.Replace(text, "_x([0-9a-fA-F]{4})_",
            m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());

    private static string EncodeText(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, "_(?=x[0-9a-fA-F]{4}_)", "_x005F_");

    public sealed record Cell(string Address, string Value, bool Numeric, string Locked, Appearance? Style = null);
    private static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private readonly byte[] source;
    private readonly Dictionary<string, XDocument> parts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> paths = new();
    private readonly Dictionary<(string, string), Cell> originals = new();
    private ImmutableDictionary<(string, string), Cell> changes = ImmutableDictionary<(string, string), Cell>.Empty;
    private readonly Dictionary<string, List<Cell>> sheets = new();
    public IEnumerable<string> Names => sheets.Keys;
    public int Count => changes.Count + sizes.Count + regions.Count;
    public string FilePath { get; }
    public IEnumerable<Cell> Cells(string sheet) =>
        sheets[sheet].Select(c => Get(sheet, c.Address)).Concat(changes.Where(p =>
            p.Key.Item1 == sheet && !originals.ContainsKey(p.Key)).Select(p => p.Value));

    public WorkbookEdits(string path, CancellationToken token = default)
    {
        FilePath = Path.GetFullPath(path);
        using var file = File.OpenRead(FilePath);
        if (file.Length > 32 * 1024 * 1024) throw new InvalidDataException("编辑限 32 MiB 以内的工作簿。");
        source = new byte[(int)file.Length];
        file.ReadExactly(source);
        using var zip = new ZipArchive(new MemoryStream(source), ZipArchiveMode.Read);
        if (zip.Entries.Count > 4096 || zip.Entries.Sum(e => e.Length) > 96 * 1024 * 1024 ||
            zip.Entries.Any(e => e.FullName.StartsWith("_xmlsignatures/", StringComparison.OrdinalIgnoreCase)) ||
            zip.Entries.Select(e => e.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != zip.Entries.Count)
            throw new InvalidDataException("工作簿过大、已签名或包含重复部件，仅可预览。");

        XDocument Read(string name)
        {
            token.ThrowIfCancellationRequested();
            var entry = zip.GetEntry(name) ?? throw new InvalidDataException($"缺少部件 {name}");
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 16_000_000, XmlResolver = null
            });
            var doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            parts.Add(name, doc);
            return doc;
        }
        var book = Read("xl/workbook.xml");
        if (book.Root?.Element(Ns + "workbookProtection")?.HasAttributes == true)
            throw new InvalidDataException("受保护工作簿仅可预览。");
        var rels = Read("xl/_rels/workbook.xml.rels").Root!.Elements().ToDictionary(x => (string)x.Attribute("Id")!);
        static string Text(XElement item) => DecodeText(string.Concat(item.Descendants(Ns + "t")
            .Where(t => t.Parent?.Name != Ns + "rPh").Select(t => t.Value)));
        var strings = zip.GetEntry("xl/sharedStrings.xml") == null ? Array.Empty<XElement>() :
            Read("xl/sharedStrings.xml").Root!.Elements(Ns + "si").ToArray();
        var shared = strings.Select(Text).ToArray();
        if (zip.GetEntry("xl/styles.xml") != null)
        {
            try { Read("xl/styles.xml"); }
            catch (XmlException) { /* A malformed style part must never be rewritten. */ }
        }
        foreach (var sheet in book.Descendants(Ns + "sheet"))
        {
            var name = (string)sheet.Attribute("name")!;
            if (((string?)sheet.Attribute("state") ?? "visible") != "visible") continue;
            var id = sheet.Attributes().Single(a => a.Name.LocalName == "id").Value;
            var rel = rels[id];
            if (!((string?)rel.Attribute("Type") ?? "").EndsWith("/worksheet", StringComparison.Ordinal)) continue;
            var target = (string)rel.Attribute("Target")!;
            var part = target.StartsWith('/') ? target[1..] : "xl/" + target;
            var xml = Read(part);
            paths.Add(name, part);
            var rows = sheets[name] = [];
            var guard = xml.Root!.Element(Ns + "sheetProtection") != null ? "工作表保护" :
                xml.Descendants(Ns + "f").Any(f => f.Attribute("ref") != null) ? "含区域公式" :
                xml.Descendants(Ns + "tableParts").Any() ? "含结构化表" : "";
            guards[name] = guard;
            ReadSizes(name, xml.Root);
            var columnStyles = new int[16385];
            foreach (var col in xml.Root.Elements(Ns + "cols").Elements(Ns + "col"))
            {
                if ((int?)col.Attribute("style") is not int style) continue;
                var min = (int)col.Attribute("min")!;
                var max = (int)col.Attribute("max")!;
                if (min < 1 || max > 16384 || max < min) throw new InvalidDataException("列样式范围无效。");
                Array.Fill(columnStyles, style, min, max - min + 1);
            }
            inheritedColumns[name] = columnStyles;
            long inferred = 0;
            foreach (var row in xml.Root.Element(Ns + "sheetData")!.Elements(Ns + "row"))
            {
                inferred = (long?)row.Attribute("r") ?? inferred + 1;
                if ((int?)row.Attribute("s") is int style && (bool?)row.Attribute("customFormat") != false)
                    inheritedRows[(name, inferred)] = style;
            }
            merged[name] = xml.Descendants(Ns + "mergeCell").Select(m =>
            {
                var range = ((string)m.Attribute("ref")!).Split(':');
                return new Region(Parse(range[0]), Parse(range[^1]));
            }).ToImmutableHashSet();
            foreach (var node in xml.Root.Element(Ns + "sheetData")!.Elements(Ns + "row").Elements(Ns + "c"))
            {
                token.ThrowIfCancellationRequested();
                if (originals.Count >= 100_000) throw new InvalidDataException("编辑最多支持 10 万个已存储单元格。");
                var address = (string?)node.Attribute("r") ?? throw new InvalidDataException("缺少单元格地址。");
                var key = (name, address);
                var type = (string?)node.Attribute("t") ?? "n";
                var value = node.Element(Ns + "v")?.Value ?? "";
                var formula = node.Element(Ns + "f");
                var rich = type == "s" && formula == null ? strings[int.Parse(value, CultureInfo.InvariantCulture)] :
                    node.Element(Ns + "is");
                var reason = formula != null ? "公式" : guard != "" ? guard :
                    rich?.Elements(Ns + "r").Any() == true ? "富文本" :
                    type is not ("n" or "s" or "inlineStr") || node.Attribute("cm") != null ||
                    node.Attribute("vm") != null ? "特殊类型" : "";
                if (rich != null) value = type == "s" ? shared[int.Parse(value, CultureInfo.InvariantCulture)] : Text(rich);
                if (formula != null)
                {
                    value = "=" + formula.Value;
                    if (formula.HasAttributes || node.Attribute("cm") != null || node.Attribute("vm") != null)
                        specialFormulas.Add(key);
                }
                var cell = new Cell(address, value, type == "n" && value.Length > 0, reason);
                if ((int?)node.Attribute("s") is int explicitId) styleIds[key] = explicitId;
                originals.Add(key, cell);
                rows.Add(cell);
            }
        }
        if (sheets.Count == 0) throw new InvalidDataException("没有可显示的工作表。");
    }

    public void Set(string sheet, string address, string value, bool numeric)
    {
        var original = Get(sheet, address);
        if (original.Locked.Length > 0) throw new InvalidOperationException(original.Locked);
        if (value.Length > 32767) throw new InvalidDataException("单元格超过 32767 字符。");
        XmlConvert.VerifyXmlChars(value);
        if (value.Length == 0) numeric = false;
        if (numeric && (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ||
            !double.IsFinite(n) || value.Contains('\0'))) throw new InvalidDataException("请输入有效数字。");
        var edit = original with { Value = value, Numeric = numeric };
        Apply(sheet, new[] { edit });
    }

    public void Save(string? copy = null)
    {
        var destination = copy == null ? FilePath : Path.GetFullPath(copy);
        if (!Path.GetExtension(destination).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 .xlsx 文件。");
        var temp = Path.Combine(Path.GetDirectoryName(destination)!, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temp, source);
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Update))
            {
                void Write(string path, XDocument doc)
                {
                    using var stream = zip.GetEntry(path)!.Open();
                    stream.SetLength(0);
                    using var writer = XmlWriter.Create(stream, new XmlWriterSettings { NewLineHandling = NewLineHandling.Entitize });
                    doc.Save(writer);
                }
                var styles = changes.Values.Any(c => c.Style != null)
                    ? new XDocument(parts["xl/styles.xml"]) : null;
                var cache = new Dictionary<(int, Appearance), int>();
                if (changes.Any(p => p.Value.Locked == "公式" || originals.GetValueOrDefault(p.Key)?.Locked == "公式"))
                {
                    // The previous dependency order is no longer valid. Excel rebuilds this optional part.
                    var rels = new XDocument(parts["xl/_rels/workbook.xml.rels"]);
                    var chains = rels.Root!.Elements().Where(e =>
                        ((string?)e.Attribute("Type"))?.EndsWith("/calcChain", StringComparison.Ordinal) == true).ToArray();
                    if (chains.Length > 0)
                    {
                        XDocument types;
                        using (var stream = zip.GetEntry("[Content_Types].xml")!.Open())
                            types = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
                        foreach (var chain in chains)
                        {
                            var target = (string)chain.Attribute("Target")!;
                            var part = target.StartsWith('/') ? target[1..] : "xl/" + target;
                            var entry = zip.GetEntry(part);
                            if (entry == null || !entry.Name.Equals("calcChain.xml", StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException("不支持的计算链路径，未保存。");
                            entry.Delete();
                            types.Root!.Elements().Where(e => (string?)e.Attribute("PartName") == "/" + part).Remove();
                            chain.Remove();
                        }
                        Write("[Content_Types].xml", types);
                        Write("xl/_rels/workbook.xml.rels", rels);
                    }
                }
                var bySheet = changes.ToLookup(p => p.Key.Item1);
                var recalculate = changes.Any(p => p.Value.Locked == "公式" || originals.GetValueOrDefault(p.Key)?.Locked == "公式" ||
                    originals.GetValueOrDefault(p.Key)?.Value != p.Value.Value || originals.GetValueOrDefault(p.Key)?.Numeric != p.Value.Numeric);
                var linked = sheets.Where(s => recalculate && guards[s.Key] == "" &&
                    s.Value.Any(c => c.Locked == "公式" && c.Value.Contains('!'))).Select(s => s.Key);
                foreach (var name in bySheet.Select(g => g.Key).Concat(sizes.Keys.Select(k => k.Sheet))
                    .Concat(regions.Keys).Concat(linked).Distinct())
                {
                    var group = bySheet[name];
                    var path = paths[name];
                    var doc = new XDocument(parts[path]);
                    var map = doc.Root!.Element(Ns + "sheetData")!.Elements(Ns + "row").Elements(Ns + "c")
                        .ToDictionary(x => (string)x.Attribute("r")!);
                    InsertMissing(doc, map, group.Select(p => p.Value.Address));
                    foreach (var pair in group)
                    {
                        var cell = pair.Value;
                        var node = map[cell.Address];
                        if (cell.Style is { } patch)
                        {
                            var key = (EffectiveStyle(name, cell.Address), patch);
                            if (!cache.TryGetValue(key, out var index))
                                cache[key] = index = AddStyle(styles!.Root!, key.Item1, patch);
                            node.SetAttributeValue("s", index);
                        }
                        var old = originals.GetValueOrDefault(pair.Key);
                        if (cell.Locked == "公式")
                        {
                            node.Elements(Ns + "is").Remove();
                            node.Elements(Ns + "v").Remove();
                            node.Elements(Ns + "f").Remove();
                            node.Attribute("t")?.Remove();
                            node.AddFirst(new XElement(Ns + "f", cell.Value[1..]));
                            continue;
                        }
                        if (old?.Locked == "公式") node.Elements(Ns + "f").Remove();
                        if (old == null ? cell.Value.Length == 0 : old.Locked != "公式" && old.Value == cell.Value && old.Numeric == cell.Numeric)
                            continue;
                        if (cell.Value.Length == 0)
                        {
                            node.Elements(Ns + "v").Remove();
                            node.Elements(Ns + "is").Remove();
                            node.Attribute("t")?.Remove();
                            continue;
                        }
                        node.Elements(Ns + "v").Remove();
                        node.Elements(Ns + "is").Remove();
                        node.SetAttributeValue("t", cell.Numeric ? "n" : "inlineStr");
                        node.AddFirst(cell.Numeric ? new XElement(Ns + "v", cell.Value.Trim()) :
                            new XElement(Ns + "is", new XElement(Ns + "t",
                                new XAttribute(XNamespace.Xml + "space", "preserve"), EncodeText(cell.Value))));
                    }
                    if (recalculate) RefreshFormulaValues(name, map);
                    WriteSizes(name, doc);
                    WriteMerges(name, doc);
                    Write(path, doc);
                }
                if (styles != null) Write("xl/styles.xml", styles);
                var book = new XDocument(parts["xl/workbook.xml"]);
                var calc = book.Root!.Element(Ns + "calcPr");
                if (calc == null)
                {
                    calc = new XElement(Ns + "calcPr");
                    var next = book.Root.Elements().FirstOrDefault(x => x.Name.LocalName is
                        "oleSize" or "customWorkbookViews" or "pivotCaches" or "smartTagPr" or "smartTagTypes" or
                        "webPublishing" or "fileRecoveryPr" or "webPublishObjects" or "extLst");
                    if (next != null) next.AddBeforeSelf(calc);
                    else book.Root.Add(calc);
                }
                calc.SetAttributeValue("fullCalcOnLoad", "1");
                Write("xl/workbook.xml", book);
            }
            if (copy == null)
            {
                using var current = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (!SHA256.HashData(current).SequenceEqual(SHA256.HashData(source)))
                    throw new IOException("原文件已更改，请另存为新文件。");
                File.Replace(temp, destination, null);
            }
            else File.Move(temp, destination);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
