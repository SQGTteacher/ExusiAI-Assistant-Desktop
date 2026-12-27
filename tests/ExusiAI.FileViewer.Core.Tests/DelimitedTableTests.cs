using System.Text;
using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class DelimitedTableTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private readonly FileViewerProviderRegistry providers = new([new CsvFileViewerProvider()]);

    [Theory]
    [InlineData(".csv")]
    [InlineData(".tsv")]
    public async Task ViewExportUsesOnlySnapshotAndCancellationPreservesDestination(string extension)
    {
        var path = Path.Combine(root.FullName, "all.csv");
        var destination = Path.Combine(root.FullName, "result" + extension);
        await File.WriteAllTextAsync(path, "hidden,42");
        await using var source = await providers.OpenAsync(path);
        System.Collections.Immutable.ImmutableArray<string>[] rows =
            [["name", "grade"], ["a,b\t\"c\nd", "90"]];
        await File.WriteAllTextAsync(destination, "original");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ViewerDocumentExporter.ExportViewAsync(source, rows, destination, new CancellationToken(true)));
        Assert.Equal("original", await File.ReadAllTextAsync(destination));
        await ViewerDocumentExporter.ExportViewAsync(source, rows, destination);
        await using var copy = await providers.OpenAsync(destination);
        var table = Assert.IsAssignableFrom<ITabularPreviewDocument>(copy);
        var actual = new List<string[]>();
        await foreach (var page in table.ReadPagesAsync())
            actual.AddRange(page.Rows.Select(row => row.ToArray()));
        Assert.Equal(2, actual.Count);
        Assert.Equal(rows[0].ToArray(), actual[0]);
        Assert.Equal(rows[1].ToArray(), actual[1]);
    }

    [Theory]
    [InlineData(".tsv", ".csv")]
    [InlineData(".CSV", ".TSV")]
    [InlineData(".TSV", ".tsv")]
    public async Task RoundTripPreservesFields(string sourceExtension, string targetExtension)
    {
        var path = Path.Combine(root.FullName, "source" + sourceExtension);
        var destination = Path.Combine(root.FullName, "copy" + targetExtension);
        var sep = sourceExtension.Equals(".csv", StringComparison.OrdinalIgnoreCase) ? "," : "\t";
        var fields = new[] { "甲", "a,b", "a\tb", "a\"b", "a\r\nb", "", "" };
        await File.WriteAllTextAsync(path, string.Join(sep, fields.Select(x => "\"" + x.Replace("\"", "\"\"") + "\"")), Encoding.UTF8);
        await using var source = await providers.OpenAsync(path);
        Assert.Equal(sourceExtension[1..].ToUpperInvariant(), source.Info.FormatName);
        await ViewerDocumentExporter.ExportAsync(source, destination);
        await using var copy = await providers.OpenAsync(destination);
        var table = Assert.IsAssignableFrom<ITabularPreviewDocument>(copy);
        var pages = new List<TabularPage>();
        await foreach (var page in table.ReadPagesAsync()) pages.Add(page);
        Assert.Equal(fields, Assert.Single(Assert.Single(pages).Rows).ToArray());
    }

    [Theory]
    [InlineData(8190)]
    [InlineData(8191)]
    [InlineData(8192)]
    [InlineData(65534)]
    [InlineData(65535)]
    public async Task QuotedFieldsSurviveBufferBoundaries(int size)
    {
        var path = Path.Combine(root.FullName, "table.tsv");
        var prefix = new string('x', size);
        await File.WriteAllTextAsync(path, "\"" + prefix + "\"\"y\"\tend\r\nnext\trow");
        await using var source = await providers.OpenAsync(path);
        var table = Assert.IsAssignableFrom<ITabularPreviewDocument>(source);
        await using var pages = table.ReadPagesAsync().GetAsyncEnumerator();
        Assert.True(await pages.MoveNextAsync());
        Assert.Equal(prefix + "\"y", pages.Current.Rows[0][0]);
        Assert.Equal("end", pages.Current.Rows[0][1]);
        Assert.Equal("next", pages.Current.Rows[1][0]);
    }

    [Fact]
    public async Task SearchAndJumpUseRecordsAcrossPages()
    {
        var path = Path.Combine(root.FullName, "schedule.tsv");
        await File.WriteAllTextAsync(path, "a\tb\r\"c\nd\"\te\r3\t数学\r4\tlast", Encoding.Unicode);
        var options = new ViewerOpenOptions { CsvRowsPerPage = 2 };
        await using var source = await providers.OpenAsync(path, options);
        var hit = Assert.Single(await ViewerSearchService.SearchWithOptionsAsync(source, "数学", new(WholeCell: true)));
        Assert.Equal(3, hit.PrimaryIndex);
        Assert.Equal(2, hit.SecondaryIndex);
        await using var jump = TableNavigation.ReadFromCellAsync(providers, path, null, new(3, 2), options).GetAsyncEnumerator();
        Assert.True(await jump.MoveNextAsync());
        Assert.Equal("数学", jump.Current.Rows[0][1]);
    }

    [Theory]
    [InlineData("a\tb\tc")]
    [InlineData("abcd")]
    [InlineData("\"a")]
    [InlineData(null)]
    public async Task InvalidInputLeavesExistingDestinationUntouched(string? input)
    {
        var path = Path.Combine(root.FullName, "table.tsv");
        if (input is null) await File.WriteAllBytesAsync(path, [0x80, 0x80]);
        else await File.WriteAllTextAsync(path, input);
        var target = Path.Combine(root.FullName, "copy.csv");
        await File.WriteAllTextAsync(target, "original");
        await using var source = await providers.OpenAsync(path, new() { MaximumCsvFieldsPerRow = 2, MaximumCsvFieldCharacters = 3 });
        await Assert.ThrowsAsync<FileRejectedException>(() => ViewerDocumentExporter.ExportAsync(source, target));
        Assert.Equal("original", await File.ReadAllTextAsync(target));
        Assert.Empty(root.GetFiles("*.tmp"));
    }

    public void Dispose() => root.Delete(true);
}
