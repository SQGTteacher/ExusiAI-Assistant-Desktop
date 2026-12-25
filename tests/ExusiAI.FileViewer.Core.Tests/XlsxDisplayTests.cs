using System.Globalization;
using System.IO.Compression;
using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class XlsxDisplayTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();
    private string FilePath => Path.Combine(directory.FullName, "schedule.xlsx");
    private static readonly FileViewerProviderRegistry Registry = new([new XlsxFileViewerProvider()]);

    [Theory]
    [InlineData(true, "2026-09-01,08:30,92.8%,000042,27:15:00,\"1,234.57\"")]
    [InlineData(false, "46266,0.3541666666666667,0.92754,42,1.135416666666667,1234.567")]
    public async Task ScheduleSearchAndExportUseTheSelectedSheetAndValueMode(bool display, string expected)
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "schedule.xlsx.gz.base64");
        using (var compressed = new MemoryStream(Convert.FromBase64String(await File.ReadAllTextAsync(fixture))))
        using (var input = new GZipStream(compressed, CompressionMode.Decompress))
        using (var output = File.Create(FilePath))
            await input.CopyToAsync(output);
        var original = await File.ReadAllBytesAsync(FilePath);
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            await using var document = await Registry.OpenAsync(FilePath, new ViewerOpenOptions
            {
                SpreadsheetRowsPerPage = 1,
                UseSpreadsheetDisplayValues = display
            });
            var workbook = Assert.IsAssignableFrom<IWorkbookPreviewDocument>(document);
            Assert.Empty(await ViewerSearchService.SearchAsync(document, "92.8%"));
            workbook.SelectWorksheet(1);
            var match = Assert.Single(await ViewerSearchService.SearchAsync(document, display ? "92.8%" : "0.92754"));
            Assert.Equal(2, match.PrimaryIndex);
            Assert.Equal(3, match.SecondaryIndex);
            var csv = Path.Combine(directory.FullName, "output.csv");
            await ViewerDocumentExporter.ExportAsync(document, csv);
            Assert.Equal(expected, (await File.ReadAllLinesAsync(csv))[1]);
            Assert.Equal(original, await File.ReadAllBytesAsync(FilePath));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData("0", "1", "1900-01-01")]
    [InlineData("false", "59", "1900-02-28")]
    [InlineData("0", "60", "1900-02-29")]
    [InlineData("0", "61", "1900-03-01")]
    [InlineData("true", "0", "1904-01-01")]
    [InlineData("1", "60", "1904-03-01")]
    [InlineData("0", "2958465", "9999-12-31")]
    [InlineData("1", "2958465", "2958465")]
    [InlineData("0", "-1", "-1")]
    public async Task DateSystemsAndBoundaries(string date1904, string raw, string expected)
    {
        WriteWorkbook($"<c s='1'><v>{raw}</v></c>", "<xf numFmtId='14'/>", date1904: date1904);
        Assert.Equal(expected, Assert.Single(await RowAsync()));
    }

    [Theory]
    [InlineData(1, "-2.5", "-3")]
    [InlineData(2, "91.245", "91.25")]
    [InlineData(4, "1000", "1,000.00")]
    [InlineData(9, "0.855", "86%")]
    [InlineData(10, "1.2345E-1", "12.35%")]
    [InlineData(20, "2.75", "18:00")]
    [InlineData(21, "0.5", "12:00:00")]
    [InlineData(22, "61.5", "1900-03-01 12:00")]
    [InlineData(18, "0.5005", "12:00")]
    [InlineData(20, "0.3333333333333333", "08:00")]
    [InlineData(20, "0.99999", "23:59")]
    [InlineData(21, "0.5005", "12:00:43")]
    [InlineData(22, "61.999999", "1900-03-01 23:59")]
    [InlineData(22, "61.5005", "1900-03-01 12:00")]
    [InlineData(46, "1.5", "36:00:00")]
    [InlineData(10, "79228162514264337593543950335", "79228162514264337593543950335")]
    [InlineData(10, "1E+300", "1E+300")]
    [InlineData(14, "NaN", "NaN")]
    public async Task FormatsCachedNumericValuesWithoutRunningFormulas(int id, string raw, string expected)
    {
        WriteWorkbook($"<c t='n' s='1'><f>1+1</f><v>{raw}</v></c><c s='1'><f>42</f></c>", $"<xf numFmtId='{id}'/>");
        Assert.Equal(new[] { expected, "" }, await RowAsync());
    }

    [Fact]
    public async Task StylesDoNotCoerceTextOrShiftWhenAnIndexIsUnsupported()
    {
        WriteWorkbook("""
            <c s="1"><v>60</v></c><c s="2"><v>60</v></c><c s="3"><v>60</v></c>
            <c s="4"><v>60.5</v></c><c t="str" s="4"><v>60</v></c>
            <c s="4" t="inlineStr"><is><t>60</t></is></c><c s="4" t="b"><v>1</v></c>
            <c s="99"><v>60</v></c><c s="-1"><v>60</v></c><c s="4" t="e"><v>#DIV/0!</v></c>
            """, """
            <xf numFmtId="14" applyNumberFormat="0"/><xf/><xf numFmtId="164"/><xf numFmtId="165"/>
            """, """
            <numFmt numFmtId="164" formatCode="[Red]0.0;0.00"/>
            <numFmt numFmtId="165" formatCode="yyyy-mm-dd hh:mm:ss"/>
            """);
        Assert.Equal(new[] { "60", "60", "60", "1900-02-29 12:00:00", "60", "60", "TRUE", "60", "60", "#DIV/0!" },
            await RowAsync());
    }

    [Theory]
    [InlineData("yyyy年mm月dd日")]
    [InlineData("yyyy\"年\"m\"月\"d\"日\"")]
    [InlineData(@"yyyy\/m\/d")]
    [InlineData(@"yyyy\-mm\-dd")]
    public async Task RecognizesCommonCalendarFormats(string format)
    {
        WriteWorkbook("<c s='1'><v>46266</v></c>", "<xf numFmtId='164'/>",
            $"<numFmt numFmtId='164' formatCode='{format}'/>");
        Assert.Equal("2026-09-01", Assert.Single(await RowAsync()));
    }

    [Fact]
    public async Task VeryLongColumnReferenceIsRejectedWithoutArithmeticOverflow()
    {
        WriteWorkbook("<c r='ZZZZZZZZZZZZZZZZZZZZZZZ1'><v>0</v></c>", "");
        await Assert.ThrowsAsync<FileRejectedException>(() => RowAsync());
    }

    [Fact]
    public async Task UntrustedOrExcessiveStylesCannotExpandCellOutput()
    {
        WriteWorkbook("<c s='1'><v>42</v></c>", "<xf numFmtId='164'/>",
            "<numFmt numFmtId='164' formatCode='000000'/>");
        Assert.Equal("42", Assert.Single(await RowAsync(new ViewerOpenOptions { MaximumCsvFieldCharacters = 3 })));
    }

    [Fact]
    public async Task ExternalStylesAreIgnored()
    {
        WriteWorkbook("<c s='1'><v>42</v></c>", "<xf numFmtId='14'/>", external: true);
        Assert.Equal("42", Assert.Single(await RowAsync()));
    }

    [Fact]
    public async Task OversizedStyleTablesAreRejectedAndRawValuesRemainReadable()
    {
        WriteWorkbook("<c s='1'><v>42</v></c>", string.Concat(Enumerable.Repeat("<xf/>", 65_536)));
        await Assert.ThrowsAsync<FileRejectedException>(() => RowAsync());
        Assert.Equal("42", Assert.Single(await RowAsync(new ViewerOpenOptions { UseSpreadsheetDisplayValues = false })));
    }

    private async Task<string[]> RowAsync(ViewerOpenOptions? options = null)
    {
        await using var document = await Registry.OpenAsync(FilePath, options);
        await foreach (var page in ((ITabularPreviewDocument)document).ReadPagesAsync())
            return page.Rows.Single().ToArray();
        throw new InvalidOperationException("Missing sheet rows.");
    }

    private void WriteWorkbook(string cells, string styles, string custom = "", string date1904 = "0", bool external = false)
    {
        const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        using var zip = ZipFile.Open(FilePath, ZipArchiveMode.Create);
        void Part(string name, string content)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.NoCompression).Open());
            writer.Write(content);
        }
        var target = external ? "Target='https://example.invalid/styles.xml' TargetMode='External'" : "Target='custom/format.xml'";
        Part("xl/workbook.xml", $"<workbook xmlns='{ns}' xmlns:r='{rel}'><workbookPr date1904='{date1904}'/><sheets><sheet name='课表' r:id='w'/></sheets></workbook>");
        Part("xl/_rels/workbook.xml.rels", $"""
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                <Relationship Id="w" Type="{rel}/worksheet" Target="sheet.xml"/>
                <Relationship Id="s" Type="{rel}/styles" {target}/>
            </Relationships>
            """);
        Part("xl/sheet.xml", $"<worksheet xmlns='{ns}'><sheetData><row>{cells}</row></sheetData></worksheet>");
        Part(external ? "xl/styles.xml" : "xl/custom/format.xml", $"""
            <styleSheet xmlns="{ns}"><numFmts>{custom}</numFmts>
            <cellStyleXfs><xf numFmtId="14"/></cellStyleXfs>
            <cellXfs><xf numFmtId="0"/>{styles}</cellXfs></styleSheet>
            """);
    }

    public void Dispose() => directory.Delete(true);
}
