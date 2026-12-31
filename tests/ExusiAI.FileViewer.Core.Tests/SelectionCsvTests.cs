using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class SelectionCsvTests
{
    [Theory]
    [InlineData("-1E100", "-1E100")]
    [InlineData("+1E100", "+1E100")]
    [InlineData("-1E999", "'-1E999")]
    [InlineData("+SUM(A1)", "'+SUM(A1)")]
    [InlineData("-12+1", "'-12+1")]
    public void PreservesOnlyFiniteSignedNumbers(string input, string expected) =>
        Assert.Equal(expected, SelectionCsv.Encode(new Dictionary<(long, int), string> { [(1, 1)] = input }));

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
