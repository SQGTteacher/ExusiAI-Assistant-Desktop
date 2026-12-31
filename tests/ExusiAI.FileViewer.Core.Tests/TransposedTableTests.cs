using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class TransposedTableTests
{
    [Fact]
    public void PreservesHolesAndOffsets()
    {
        var cells = new Dictionary<(long, int), string>
        {
            [(6, 9)] = "d", [(5, 8)] = " a ", [(6, 8)] = "", [(5, 9)] = "b"
        };
        Assert.Equal(" a \t\r\nb\td", TransposedTable.Copy(cells));
        cells.Remove((6, 8));
        Assert.Throws<InvalidOperationException>(() => TransposedTable.Copy(cells));
    }

    [Fact]
    public void RejectsGapsAndEmbeddedTabs()
    {
        var cells = new Dictionary<(long, int), string> { [(1, 1)] = "x", [(1, 3)] = "y" };
        Assert.Throws<InvalidOperationException>(() => TransposedTable.Copy(cells));
        cells.Remove((1, 3));
        cells[(1, 1)] = "x\ty";
        Assert.Throws<InvalidOperationException>(() => TransposedTable.Copy(cells));
    }
}
