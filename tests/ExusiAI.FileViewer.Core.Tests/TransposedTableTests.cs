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
    public void RejectsGapsAndNullCharacters()
    {
        var cells = new Dictionary<(long, int), string> { [(1, 1)] = "x", [(1, 3)] = "y" };
        Assert.Throws<InvalidOperationException>(() => TransposedTable.Copy(cells));
        cells.Remove((1, 3));
        cells[(1, 1)] = "x\0y";
        Assert.Throws<InvalidOperationException>(() => TransposedTable.Copy(cells));
    }

    [Fact]
    public void EscapesClipboardRecordsIncludingFinalEmptyRow()
    {
        var cells = new Dictionary<(long, int), string>
        {
            [(2, 1)] = "a\"b", [(2, 2)] = "x\ty", [(2, 3)] = "a\nb", [(2, 4)] = ""
        };
        Assert.Equal("\"a\"\"b\"\r\n\"x\ty\"\r\n\"a\nb\"\r\n\"\"", TransposedTable.Copy(cells));
    }
}
