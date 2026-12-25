using System.IO.Compression;
using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class TableNavigationTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();
    private readonly FileViewerProviderRegistry providers = new([new CsvFileViewerProvider(), new XlsxFileViewerProvider()]);
    private readonly ViewerOpenOptions options = new() { SpreadsheetRowsPerPage = 2, CsvRowsPerPage = 2 };

    [Theory]
    [InlineData("A1", 1, 1)]
    [InlineData("Z12", 12, 26)]
    [InlineData("AA10", 10, 27)]
    [InlineData("BL33", 33, 64)]
    [InlineData("BM33", 33, 65)]
    [InlineData("ZZ200", 200, 702)]
    [InlineData("AAA1", 1, 703)]
    [InlineData("XFD1048576", 1048576, 16384)]
    public void CellNamesRoundTrip(string address, int row, int column)
    {
        Assert.True(TableCellAddress.TryParse($" {address.ToLowerInvariant()} ", out var parsed));
        Assert.Equal(new TableCellAddress(row, column), parsed);
        Assert.Equal(address, parsed.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("A0")]
    [InlineData("1")]
    [InlineData("AB")]
    [InlineData("A1:B2")]
    [InlineData("A-1")]
    [InlineData("A 12")]
    [InlineData("A9223372036854775808")]
    [InlineData("ZZZZZZZZZZZZZZZZZZZZ1")]
    public void RejectsInvalidOrOverflowingAddresses(string value) =>
        Assert.False(TableCellAddress.TryParse(value, out _));

    [Fact]
    public async Task SparseRowsKeepOriginalAddressesWithoutAllocatingMissingRows()
    {
        var path = Workbook("""
            <row r="3"><c r="A3"><v>1</v></c></row>
            <row><c r="AA400"><v>marker</v></c></row>
            <row><c><v>implicit</v></c></row>
            <row r="1048576"><c r="XFD1048576"><v>last</v></c></row>
            """);
        await using var file = await providers.OpenAsync(path, options);
        var book = Assert.IsAssignableFrom<IWorkbookPreviewDocument>(file);
        book.SelectWorksheet(1);
        var pages = new List<TabularPage>();
        await foreach (var page in book.ReadPagesAsync()) pages.Add(page);
        Assert.Equal(4, pages.Sum(p => p.Rows.Length));
        Assert.Equal(3, pages[0].RowNumber(0));
        Assert.Equal(400, pages[0].RowNumber(1));
        Assert.Equal(-1, pages[0].FindRow(399));
        Assert.Equal(0, pages[1].FindRow(401));
        Assert.Equal(1, pages[1].FindRow(1048576));
        Assert.Equal(2, pages[1].StartRow);
        Assert.Equal("last", pages[1].Rows[1][16383]);
        var hit = Assert.Single(await ViewerSearchService.SearchAsync(file, "marker"));
        Assert.Equal(400, hit.PrimaryIndex);
        Assert.Equal(27, hit.SecondaryIndex);
        var export = Path.Combine(directory.FullName, "out.csv");
        await ViewerDocumentExporter.ExportAsync(file, export);
        Assert.Equal(4, File.ReadLines(export).Count());
    }

    [Fact]
    public async Task JumpFindsNamedSheetAndContinuesFromTheLocatedPage()
    {
        var path = Workbook("""
            <row r="1"/><row r="2"/><row r="50"><c r="BM50"><v>hit</v></c></row>
            <row r="51"/><row r="60"><c><v>next</v></c></row>
            """);
        await using var jump = TableNavigation.ReadFromCellAsync(providers, path, "目标", new(50, 65), options)
            .GetAsyncEnumerator();
        Assert.True(await jump.MoveNextAsync());
        Assert.Equal("hit", jump.Current.Rows[0][64]);
        Assert.True(await jump.MoveNextAsync());
        Assert.Equal(60, jump.Current.RowNumber(0));
        Assert.Equal("next", jump.Current.Rows[0][0]);
        Assert.True(jump.Current.IsFinal);
        Assert.False(await jump.MoveNextAsync());
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(40, 2)]
    [InlineData(41, 1)]
    public async Task FailedJumpPreservesVisibleReader(long row, int column)
    {
        var path = Workbook("""
            <row r="1"/><row r="2"/><row r="40"><c><v>untouched</v></c></row>
            """);
        await using var file = await providers.OpenAsync(path, options);
        var book = (IWorkbookPreviewDocument)file;
        book.SelectWorksheet(1);
        await using var original = book.ReadPagesAsync().GetAsyncEnumerator();
        Assert.True(await original.MoveNextAsync());
        await using var jump = TableNavigation.ReadFromCellAsync(providers, path, "目标", new(row, column), options)
            .GetAsyncEnumerator();
        Assert.False(await jump.MoveNextAsync());
        Assert.True(await original.MoveNextAsync());
        Assert.Equal("untouched", original.Current.Rows[0][0]);
    }

    [Fact]
    public async Task CsvUsesRecordNumbersAndRespectsCancellationAfterJump()
    {
        var path = Path.Combine(directory.FullName, "rows.csv");
        await File.WriteAllTextAsync(path, "name,score\n\"one\ntwo\",42\nthree,94\n");
        using var cancellation = new CancellationTokenSource();
        await using var jump = TableNavigation.ReadFromCellAsync(providers, path, null, new(2, 2), options,
            cancellation.Token).GetAsyncEnumerator();
        Assert.True(await jump.MoveNextAsync());
        Assert.Equal(2, jump.Current.RowNumber(1));
        Assert.Equal(1, jump.Current.FindRow(2));
        Assert.Equal("42", jump.Current.Rows[1][1]);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => jump.MoveNextAsync().AsTask());
    }

    [Theory]
    [InlineData("<row r='0'/>")]
    [InlineData("<row r='1048577'/>")]
    [InlineData("<row r='1'/><row r='1'/>")]
    [InlineData("<row r='5'/><row r='2'/>")]
    [InlineData("<row r='2'><c r='A3'/></row>")]
    [InlineData("<row><c r='A2'/><c r='B3'/></row>")]
    [InlineData("<row><c r='XFE1'/></row>")]
    public async Task InvalidCoordinatesAreRejected(string rows)
    {
        var path = Workbook(rows);
        await using var jump = TableNavigation.ReadFromCellAsync(providers, path, "目标", new(1, 1), options)
            .GetAsyncEnumerator();
        await Assert.ThrowsAsync<FileRejectedException>(() => jump.MoveNextAsync().AsTask());
    }

    [Fact]
    public async Task RemovedSheetCannotSilentlyRedirectToFirstWorksheet()
    {
        var path = Workbook("<row r='1'/>");
        await using var jump = TableNavigation.ReadFromCellAsync(providers, path, "已删除", new(1, 1), options)
            .GetAsyncEnumerator();
        await Assert.ThrowsAsync<InvalidDataException>(() => jump.MoveNextAsync().AsTask());
    }

    private string Workbook(string rows)
    {
        const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var path = Path.Combine(directory.FullName, "sparse.xlsx");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Write(string name, string content)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(content);
        }
        Write("xl/workbook.xml", $"""
            <workbook xmlns="{ns}" xmlns:r="{rel}"><sheets>
              <sheet name="首页" r:id="a"/><sheet name="目标" r:id="b"/>
            </sheets></workbook>
            """);
        Write("xl/_rels/workbook.xml.rels", $"""
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="a" Type="{rel}/worksheet" Target="one.xml"/>
              <Relationship Id="b" Type="{rel}/worksheet" Target="two.xml"/>
            </Relationships>
            """);
        Write("xl/one.xml", $"<worksheet xmlns='{ns}'><sheetData/></worksheet>");
        Write("xl/two.xml", $"<worksheet xmlns='{ns}'><sheetData>{rows}</sheetData></worksheet>");
        return path;
    }

    public void Dispose() => directory.Delete(true);
}
