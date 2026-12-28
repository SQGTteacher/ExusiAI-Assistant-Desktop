using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;

namespace ExusiAI.FileViewer.Core;

public sealed class XlsxFileViewerProvider : IFileViewerProvider
{
    private static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".xlsx" };

    public string Id => "exusiai.viewer.xlsx";
    public int Priority => 100;
    public IReadOnlySet<string> SupportedExtensions => Extensions;

    public ValueTask<ViewerDocument> OpenAsync(string filePath, ViewerOpenOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = SafeFileAccess.Inspect(filePath, options);

        IReadOnlyList<XlsxWorksheet> worksheets;
        bool date1904;
        string? stylesPart;
        using (var package = OpenXmlPackageGuard.Open(info, options))
        {
            worksheets = XlsxPackageReader.ReadWorksheets(package, out date1904, out stylesPart);
            using var worksheetReader = package.OpenRequiredXml(worksheets[0].PartName);
        }

        ViewerDocument document = new StreamingXlsxDocument(info, options, worksheets, date1904, stylesPart);
        return ValueTask.FromResult(document);
    }
}

public sealed class StreamingXlsxDocument : ViewerDocument, IWorkbookPreviewDocument
{
    private readonly FileInfo file;
    private readonly ViewerOpenOptions options;
    private readonly IReadOnlyList<XlsxWorksheet> worksheets;
    private readonly bool date1904;
    private readonly string? stylesPart;
    private int activeWorksheetIndex;
    private int reading;
    private bool disposed;

    internal StreamingXlsxDocument(FileInfo file, ViewerOpenOptions options, IReadOnlyList<XlsxWorksheet> worksheets,
        bool date1904, string? stylesPart)
        : base(new(
            file.FullName,
            file.Name,
            $"XLSX · {worksheets.Count:N0} 个工作表",
            file.Length,
            ViewerCapabilities.Search | ViewerCapabilities.IncrementalRead | ViewerCapabilities.Tabular,
            true,
            ImmutableArray.Create(
                "支持在工作簿内切换工作表；每次仅流式读取当前工作表，避免一次加载整本工作簿。",
                options.UseSpreadsheetDisplayValues
                    ? "常用日期、时间、百分比和数字格式已转换为显示值，复杂格式保留原值。导出 CSV 时可选择原值或显示值。"
                    : "数字按文件原值读取，日期、时间及百分比不转换。",
                "公式不会执行，仅显示文件中已有的缓存结果；复杂样式、合并单元格、图表、批注、宏和外部链接不渲染或执行。")))
    {
        this.file = file;
        this.options = options;
        this.worksheets = worksheets;
        this.date1904 = date1904;
        this.stylesPart = stylesPart;
    }

    public IReadOnlyList<string> WorksheetNames => worksheets.Select(x => x.Name).ToArray();
    public int ActiveWorksheetIndex => activeWorksheetIndex;

    public void SelectWorksheet(int index)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if ((uint)index >= (uint)worksheets.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (Volatile.Read(ref reading) != 0) throw new InvalidOperationException("Cannot change worksheets while a page reader is active.");
        activeWorksheetIndex = index;
    }

    public async IAsyncEnumerable<TabularPage> ReadPagesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Interlocked.Exchange(ref reading, 1) != 0)
            throw new InvalidOperationException("This document already has an active reader.");

        try
        {
            var worksheet = worksheets[activeWorksheetIndex];
            using var package = OpenXmlPackageGuard.Open(file, options);
            var formats = await XlsxNumberFormats.ReadAsync(package,
                options.UseSpreadsheetDisplayValues ? stylesPart : null, date1904, cancellationToken).ConfigureAwait(false);
            var sharedStrings = await XlsxPackageReader.ReadSharedStringsAsync(package, options, cancellationToken).ConfigureAwait(false);
            using var reader = package.OpenRequiredXml(worksheet.PartName);

            var page = ImmutableArray.CreateBuilder<ImmutableArray<string>>(options.SpreadsheetRowsPerPage);
            var sourceRows = ImmutableArray.CreateBuilder<long>(options.SpreadsheetRowsPerPage);
            long previousRow = 0;
            long startRow = 0;
            long rowCount = 0;

            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.NodeType != XmlNodeType.Element ||
                    reader.LocalName != "row" ||
                    reader.NamespaceURI != XlsxPackageReader.SpreadsheetNamespace)
                {
                    continue;
                }

                var (number, cells) = await XlsxPackageReader.ReadRowAsync(reader, previousRow, sharedStrings,
                    formats, options, cancellationToken).ConfigureAwait(false);
                if (number <= previousRow || number > 1_048_576)
                    throw new FileRejectedException("XLSX 行号超出范围或未按递增顺序排列。");
                previousRow = number;
                sourceRows.Add(number);
                page.Add(cells);
                rowCount++;

                if (page.Count != options.SpreadsheetRowsPerPage)
                    continue;

                yield return new(startRow, page.ToImmutable(), false) { SourceRows = sourceRows.ToImmutable() };
                startRow = rowCount;
                page.Clear();
                sourceRows.Clear();
            }

            yield return new(startRow, page.ToImmutable(), true) { SourceRows = sourceRows.ToImmutable() };
        }
        finally
        {
            Volatile.Write(ref reading, 0);
        }
    }

    public override ValueTask DisposeAsync()
    {
        disposed = true;
        return ValueTask.CompletedTask;
    }
}

internal sealed record XlsxWorksheet(string Name, string PartName);

internal static class XlsxPackageReader
{
    internal const string SpreadsheetNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string OfficeRelationshipNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationshipNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string WorksheetRelationshipSuffix = "/worksheet";

    public static IReadOnlyList<XlsxWorksheet> ReadWorksheets(OpenXmlPackageGuard package,
        out bool date1904, out string? stylesPart)
    {
        date1904 = false;
        var relationships = ReadWorkbookRelationships(package, out stylesPart);
        using var reader = package.OpenRequiredXml("xl/workbook.xml");
        var worksheets = new List<XlsxWorksheet>();

        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element ||
                reader.NamespaceURI != SpreadsheetNamespace) continue;
            if (reader.LocalName == "workbookPr" && reader.Depth == 1)
            {
                date1904 = reader.GetAttribute("date1904") is "1" or "true";
                continue;
            }
            if (reader.LocalName != "sheet") continue;

            var name = reader.GetAttribute("name");
            var relationshipId = reader.GetAttribute("id", OfficeRelationshipNamespace);
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(relationshipId))
                throw new FileRejectedException("XLSX workbook contains a worksheet with missing name or relationship id.");

            if (!relationships.TryGetValue(relationshipId, out var target))
                throw new FileRejectedException($"XLSX worksheet '{name}' references a missing or unsupported relationship.");

            worksheets.Add(new(name, ResolveWorkbookTarget(target)));
        }

        if (worksheets.Count == 0)
            throw new FileRejectedException("XLSX workbook does not contain a readable worksheet.");
        return worksheets;
    }

    private static Dictionary<string, string> ReadWorkbookRelationships(OpenXmlPackageGuard package,
        out string? stylesPart)
    {
        stylesPart = "xl/styles.xml";
        var relationships = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = package.OpenRequiredXml("xl/_rels/workbook.xml.rels");

        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element ||
                reader.LocalName != "Relationship" ||
                reader.NamespaceURI != PackageRelationshipNamespace)
            {
                continue;
            }

            var id = reader.GetAttribute("Id");
            var type = reader.GetAttribute("Type");
            var target = reader.GetAttribute("Target");
            var targetMode = reader.GetAttribute("TargetMode");

            if (type == OfficeRelationshipNamespace + "/styles")
            {
                stylesPart = string.IsNullOrWhiteSpace(target) ||
                    string.Equals(targetMode, "External", StringComparison.OrdinalIgnoreCase)
                    ? null : ResolveWorkbookTarget(target);
                continue;
            }

            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(target) ||
                string.Equals(targetMode, "External", StringComparison.OrdinalIgnoreCase) ||
                type is null || !type.EndsWith(WorksheetRelationshipSuffix, StringComparison.Ordinal))
            {
                continue;
            }

            relationships[id] = target;
        }

        return relationships;
    }

    private static string ResolveWorkbookTarget(string target)
    {
        var normalized = target.Replace('\\', '/');
        if (normalized.Contains('\0') ||
            normalized.Contains(':') ||
            normalized.Split('/').Any(segment => segment == ".."))
        {
            throw new FileRejectedException("XLSX worksheet relationship contains an unsafe target.");
        }

        normalized = normalized.TrimStart('/');
        if (normalized.StartsWith("xl/", StringComparison.Ordinal))
            return normalized;

        return $"xl/{normalized}";
    }

    public static async Task<ImmutableArray<string>> ReadSharedStringsAsync(
        OpenXmlPackageGuard package,
        ViewerOpenOptions options,
        CancellationToken cancellationToken)
    {
        using var reader = package.OpenOptionalXml("xl/sharedStrings.xml");
        if (reader is null)
            return ImmutableArray<string>.Empty;

        var values = ImmutableArray.CreateBuilder<string>();
        long totalCharacters = 0;

        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (reader.NodeType != XmlNodeType.Element ||
                reader.NamespaceURI != SpreadsheetNamespace ||
                reader.LocalName != "si")
            {
                continue;
            }

            if (values.Count >= options.MaximumSpreadsheetSharedStrings)
                throw new FileRejectedException($"XLSX shared string table exceeds the {options.MaximumSpreadsheetSharedStrings:N0}-entry safety limit.");

            using var itemReader = reader.ReadSubtree();
            var current = new StringBuilder();

            while (await itemReader.ReadAsync().ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (itemReader.NodeType != XmlNodeType.Element ||
                    itemReader.NamespaceURI != SpreadsheetNamespace ||
                    itemReader.LocalName != "t")
                {
                    continue;
                }

                var text = await itemReader.ReadElementContentAsStringAsync().ConfigureAwait(false);
                totalCharacters = checked(totalCharacters + text.Length);
                if (totalCharacters > options.MaximumXmlCharacters)
                    throw new FileRejectedException("XLSX shared strings exceed the configured XML character safety limit.");
                if (current.Length + text.Length > options.MaximumCsvFieldCharacters)
                    throw new FileRejectedException("XLSX shared string exceeds the configured cell text safety limit.");

                current.Append(text);
            }

            values.Add(WorkbookEdits.DecodeText(current.ToString()));
        }

        return values.ToImmutable();
    }

    public static async ValueTask<(long Number, ImmutableArray<string> Cells)> ReadRowAsync(
        XmlReader worksheetReader,
        long previousRow,
        ImmutableArray<string> sharedStrings,
        XlsxNumberFormats formats,
        ViewerOpenOptions options,
        CancellationToken cancellationToken)
    {
        long? number = null;
        if (worksheetReader.GetAttribute("r") is { } rowRef)
        {
            if (!long.TryParse(rowRef, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                throw new FileRejectedException("XLSX 行号无效。");
            number = parsed;
        }
        using var rowReader = worksheetReader.ReadSubtree();
        var cells = new SortedDictionary<int, string>();
        var sequentialColumn = 0;

        while (await rowReader.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rowReader.NodeType != XmlNodeType.Element ||
                rowReader.LocalName != "c" ||
                rowReader.NamespaceURI != SpreadsheetNamespace)
            {
                continue;
            }

            var column = sequentialColumn;
            if (rowReader.GetAttribute("r") is { } reference)
            {
                if (!TableCellAddress.TryParse(reference, out var cell) || (number.HasValue && cell.Row != number))
                    throw new FileRejectedException("XLSX 单元格地址无效或与所在行不一致。");
                number = cell.Row;
                column = cell.Column - 1;
            }
            sequentialColumn = column + 1;

            if (column < 0 || column >= options.MaximumSpreadsheetColumns)
                throw new FileRejectedException($"XLSX row exceeds the {options.MaximumSpreadsheetColumns:N0}-column safety limit.");

            cells[column] = await ReadCellAsync(rowReader, sharedStrings, formats, options).ConfigureAwait(false);
        }

        number ??= previousRow + 1;
        if (cells.Count == 0)
            return (number.Value, ImmutableArray<string>.Empty);

        var lastColumn = cells.Keys.Max();
        var row = ImmutableArray.CreateBuilder<string>(lastColumn + 1);
        for (var column = 0; column <= lastColumn; column++)
            row.Add(cells.TryGetValue(column, out var value) ? value : string.Empty);
        return (number.Value, row.ToImmutable());
    }

    private static async ValueTask<string> ReadCellAsync(XmlReader worksheetReader,
        ImmutableArray<string> sharedStrings, XlsxNumberFormats formats, ViewerOpenOptions options)
    {
        var cellType = worksheetReader.GetAttribute("t");
        var style = worksheetReader.GetAttribute("s");
        using var cellReader = worksheetReader.ReadSubtree();
        string? rawValue = null;
        StringBuilder? inlineText = null;

        while (await cellReader.ReadAsync().ConfigureAwait(false))
        {
            if (cellReader.NodeType != XmlNodeType.Element || cellReader.NamespaceURI != SpreadsheetNamespace)
                continue;

            if (cellReader.LocalName == "v")
            {
                rawValue = await cellReader.ReadElementContentAsStringAsync().ConfigureAwait(false);
            }
            else if (cellReader.LocalName == "t")
            {
                inlineText ??= new StringBuilder();
                var text = await cellReader.ReadElementContentAsStringAsync().ConfigureAwait(false);
                if (inlineText.Length + text.Length > options.MaximumCsvFieldCharacters)
                    throw new FileRejectedException("XLSX cell text exceeds the configured cell text safety limit.");
                inlineText.Append(text);
            }
        }

        string value;
        switch (cellType)
        {
            case "s":
                if (!int.TryParse(rawValue, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                    index < 0 || index >= sharedStrings.Length)
                {
                    throw new FileRejectedException("XLSX cell references an invalid shared string index.");
                }
                value = sharedStrings[index];
                break;
            case "inlineStr":
                value = WorkbookEdits.DecodeText(inlineText?.ToString() ?? string.Empty);
                break;
            case "b":
                value = rawValue == "1" ? "TRUE" : rawValue == "0" ? "FALSE" : rawValue ?? string.Empty;
                break;
            default:
                value = rawValue ?? inlineText?.ToString() ?? string.Empty;
                break;
        }

        if (value.Length > options.MaximumCsvFieldCharacters)
            throw new FileRejectedException("XLSX cell text exceeds the configured cell text safety limit.");

        if (cellType is null or "n" && rawValue is not null)
        {
            var display = formats.Display(value, style);
            if (display.Length <= options.MaximumCsvFieldCharacters) return display;
        }
        return value;
    }
}
