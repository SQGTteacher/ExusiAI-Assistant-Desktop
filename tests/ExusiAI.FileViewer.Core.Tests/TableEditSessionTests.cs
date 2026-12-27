using System.Text;
using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class TableEditSessionTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData(".csv", ",")]
    [InlineData(".tsv", "\t")]
    public async Task PreservesRecordsBeyondFirstPageAndRoundTripsEdits(string extension, string separator)
    {
        var path = Path.Combine(root.FullName, "grades" + extension);
        await File.WriteAllTextAsync(path, string.Join("\n", Enumerable.Range(1, 605)
            .Select(i => $"student{separator}{i}")), new UTF8Encoding(true));
        var model = await TableEditSession.OpenAsync(path);
        model.SetCell(604, 1, "甲,\"乙\"\n丙\t");
        await model.PasteAsync(0, 1, "10\t\"a\tb\"\r\n\t\"a\"\"b\nc\"\r\n");
        Assert.Equal("a\tb", model.Rows[0][2]);
        Assert.Equal("a\"b\nc", model.Rows[1][2]);
        model.Undo();
        Assert.Equal("1", model.Rows[0][1]);
        Assert.Equal(2, model.Rows[1].Length);
        model.Redo();
        await model.SaveAsync();
        Assert.False(model.Dirty);
        var copy = await TableEditSession.OpenAsync(path);
        Assert.Equal(605, copy.Rows.Count);
        Assert.Equal("甲,\"乙\"\n丙\t", copy.Rows[604][1]);
        Assert.Equal("a\"b\nc", copy.Rows[1][2]);
        Assert.Equal("", copy.Rows[1][1]);
        Assert.Equal("604", copy.Rows[603][1]);
        Assert.True((await File.ReadAllBytesAsync(path)).Take(3).SequenceEqual(Encoding.UTF8.GetPreamble()));
        model.Undo();
        Assert.True(model.Dirty);
        model.Redo();
        Assert.False(model.Dirty);
    }

    [Fact]
    public async Task StructuralChangesAreReversibleOnRaggedRows()
    {
        var path = Path.Combine(root.FullName, "x.csv");
        await File.WriteAllTextAsync(path, "a,b,c\nx");
        var model = await TableEditSession.OpenAsync(path);
        model.InsertColumn(2);
        Assert.Equal(new[] { "x", "", "" }, model.Rows[1].ToArray());
        model.DeleteColumn(0);
        model.InsertRow(1);
        model.DeleteRow(0);
        Assert.Equal(2, model.Rows.Count);
        for (int i = 0; i < 4; i++) model.Undo();
        Assert.False(model.Dirty);
        Assert.Single(model.Rows[1]);
        model.SetCell(1, 2, "z");
        Assert.False(model.CanRedo);
        Assert.Equal(new[] { "x", "", "z" }, model.Rows[1].ToArray());
        await Assert.ThrowsAsync<InvalidDataException>(() => model.PasteAsync(0, 255, "1\t2"));
        Assert.Equal("a", model.Rows[0][0]);
    }

    [Fact]
    public async Task ConflictAndCancellationKeepBothCopies()
    {
        var path = Path.Combine(root.FullName, "x.csv");
        await File.WriteAllTextAsync(path, "a,b");
        var model = await TableEditSession.OpenAsync(path);
        model.SetCell(0, 1, "z");
        await File.WriteAllTextAsync(path, "c,d");
        await Assert.ThrowsAsync<IOException>(() => model.SaveAsync());
        var target = Path.Combine(root.FullName, "saved.tsv");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            model.SaveAsync(target, new CancellationToken(true)));
        Assert.False(File.Exists(target));
        Assert.True(model.Dirty);
        await model.SaveAsync(target);
        Assert.Equal("a\tz", await File.ReadAllTextAsync(target));
        Assert.Equal("c,d", await File.ReadAllTextAsync(path));
        Assert.Empty(root.GetFiles("*.tmp"));
    }

    [Fact]
    public async Task EmptyLastRecordSurvivesSaveAndInvalidPasteIsAtomic()
    {
        var path = Path.Combine(root.FullName, "empty.csv");
        await File.WriteAllTextAsync(path, "x");
        var model = await TableEditSession.OpenAsync(path);
        model.SetCell(0, 0, "");
        await model.SaveAsync();
        Assert.Single((await TableEditSession.OpenAsync(path)).Rows);
        await Assert.ThrowsAsync<FileRejectedException>(() => model.PasteAsync(0, 0, "a\tb\n\"incomplete"));
        Assert.False(model.Dirty);
        model.DeleteRow(0);
        await model.PasteAsync(0, 0, "1\t2\n3\t4");
        Assert.Equal("4", model.Rows[1][1]);
    }
}
