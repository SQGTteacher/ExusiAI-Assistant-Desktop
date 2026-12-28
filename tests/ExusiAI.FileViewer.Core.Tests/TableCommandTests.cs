using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class TableCommandTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    public void Dispose() => root.Delete(true);

    private async Task<TableEditSession> Open(string content)
    {
        var path = Path.Combine(root.FullName, "values.csv");
        await File.WriteAllTextAsync(path, content);
        return await TableEditSession.OpenAsync(path);
    }

    [Fact]
    public async Task SparseClearsAndStructuralDeletesUseOriginalCoordinates()
    {
        var s = await Open("a,b,c,d\nx\n1,2,3,4\n5,6,7,8");
        s.ClearCells([(0, 0), (0, 2), (1, 2)]);
        Assert.Equal(new[] { "", "b", "", "d" }, s.Rows[0].ToArray());
        Assert.Single(s.Rows[1]);
        s.Undo();
        Assert.False(s.Dirty);
        s.DeleteColumns([0, 2, 2]);
        Assert.Equal(new[] { "b", "d" }, s.Rows[0].ToArray());
        Assert.Equal("", Assert.Single(s.Rows[1]));
        s.DeleteRows([0, 2, 0]);
        Assert.Equal(new[] { "6", "8" }, s.Rows[1].ToArray());
        s.Undo();
        s.Undo();
        Assert.False(s.Dirty);
        Assert.Throws<InvalidDataException>(() => s.DeleteColumns([0, 1, 2, 3]));
        Assert.False(s.Dirty);
    }

    [Fact]
    public async Task LiteralSearchAndReplaceRoundTripAsOneEdit()
    {
        var s = await Open("甲Aa,乙\nA,甲a\nx");
        Assert.Equal(new[] { (0, 0), (1, 0), (1, 1) }, s.FindCells("a").ToArray());
        Assert.Equal(1, s.ReplaceCells("a", "", (0, 0)));
        Assert.Equal("甲", s.Rows[0][0]);
        Assert.Equal(2, s.ReplaceCells("a", "中,文"));
        s.Undo();
        Assert.Equal("A", s.Rows[1][0]);
        s.Redo();
        await s.SaveAsync();
        var reopened = await TableEditSession.OpenAsync(s.FilePath);
        Assert.Equal("甲中,文", reopened.Rows[1][1]);
        Assert.Single(reopened.Rows[2]);
    }

    [Fact]
    public async Task InvalidOperationsAreAtomic()
    {
        var s = await Open("1,2\n3,x\n4,5");
        Assert.Throws<InvalidDataException>(() => s.Fill(0, 0, 2, 1, false, true));
        Assert.False(s.Dirty);
        Assert.Equal("4", s.Rows[2][0]);
        s.SetCell(2, 1, "11");
        var before = s.Rows;
        Assert.Throws<InvalidDataException>(() => s.ReplaceCells("1", new string('a', 600000)));
        Assert.Same(before, s.Rows);
    }

    [Fact]
    public async Task FillCopiesAndExtendsDecimalSeriesInEitherDirection()
    {
        var s = await Open("1.5,3,0,0\n1.0,4\n0\n0");
        s.Fill(0, 0, 3, 1, false, true);
        Assert.Equal("0.0", s.Rows[3][0]);
        Assert.Equal("6", s.Rows[3][1]);
        s.Fill(0, 0, 0, 3, true, true);
        Assert.Equal("6.0", s.Rows[0][3]);
        s.Fill(1, 0, 1, 3, true, false);
        Assert.Equal("1.0", s.Rows[1][3]);
        s.Fill(0, 1, 3, 1, false, false);
        Assert.Equal("3", s.Rows[3][1]);
        s.Undo();
        Assert.Equal("6", s.Rows[3][1]);
        for (var i = 0; i < 3; i++) s.Undo();
        Assert.False(s.Dirty);
    }
}
