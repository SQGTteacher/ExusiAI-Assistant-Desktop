using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class SearchOptionsTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();

    [Theory]
    [InlineData(false, false, 4)]
    [InlineData(false, true, 2)]
    [InlineData(true, false, 3)]
    [InlineData(true, true, 1)]
    public async Task CombinesCaseAndWholeCellFilters(bool matchCase, bool wholeCell, int count)
    {
        var path = Path.Combine(directory.FullName, "table.csv");
        await File.WriteAllTextAsync(path, "Ab,ab,xAb,Abc\n");
        await using var source = await new CsvFileViewerProvider().OpenAsync(path, ViewerOpenOptions.Default, default);
        var hits = await ViewerSearchService.SearchWithOptionsAsync(source, "Ab", new(matchCase, wholeCell));
        Assert.Equal(count, hits.Length);
        Assert.Equal(1, hits[0].SecondaryIndex);
        Assert.Equal(4, (await ViewerSearchService.SearchAsync(source, "Ab")).Length);
    }

    [Theory]
    [InlineData(1022)]
    [InlineData(1023)]
    [InlineData(1024)]
    public async Task ChunkBoundariesDoNotChangeNonOverlappingMatches(int prefix)
    {
        var path = Path.Combine(directory.FullName, "text.txt");
        await File.WriteAllTextAsync(path, new string('x', prefix) + "AAAAAaaa");
        await using var source = await new TextFileViewerProvider().OpenAsync(path, new() { TextChunkCharacters = 1024 }, default);
        var hits = await ViewerSearchService.SearchWithOptionsAsync(source, "AA", new(true, true));
        Assert.Equal(new long[] { prefix, prefix + 2 }, hits.Select(hit => hit.PrimaryIndex));
        Assert.Equal(4, (await ViewerSearchService.SearchAsync(source, "AA")).Length);
    }

    [Fact]
    public async Task LimitAppliesAfterFilteringAndCancellationStopsSearch()
    {
        var path = Path.Combine(directory.FullName, "table.csv");
        await File.WriteAllTextAsync(path, string.Concat(Enumerable.Repeat("cat,Cat,Catfish\n", 60)));
        await using var source = await new CsvFileViewerProvider().OpenAsync(path, ViewerOpenOptions.Default, default);
        var hits = await ViewerSearchService.SearchWithOptionsAsync(source, "Cat", new(true, true), 51);
        Assert.Equal(51, hits.Length);
        Assert.Equal(51, hits[^1].PrimaryIndex);
        Assert.All(hits, hit => Assert.Equal(2, hit.SecondaryIndex));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ViewerSearchService.SearchWithOptionsAsync(source, "Cat", default, cancellationToken: new(true)));
    }

    public void Dispose() => directory.Delete(true);
}
