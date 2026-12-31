using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class SelectionCsvTests
{
    [Fact]
    public void OrdersAndEscapesCells()
    {
        var cells = new Dictionary<(long, int), string>
        {
            [(6, 4)] = "", [(5, 3)] = "a,b", [(6, 3)] = " =1", [(5, 4)] = "a\"\nb"
        };
        Assert.Equal("\"a,b\",\"a\"\"\nb\"\r\n' =1,\"\"", SelectionCsv.Encode(cells));
        cells.Remove((5, 4));
        Assert.Throws<InvalidOperationException>(() => SelectionCsv.Encode(cells));
    }

    [Fact]
    public void KeepsNegativeNumbersAndFinalBlankRow() =>
        Assert.Equal("-12.5\r\n\"\"", SelectionCsv.Encode(new Dictionary<(long, int), string>
        {
            [(1, 1)] = "-12.5", [(2, 1)] = ""
        }));
}
