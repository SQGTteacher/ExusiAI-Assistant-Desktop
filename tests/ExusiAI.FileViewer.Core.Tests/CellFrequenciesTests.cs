using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class CellFrequenciesTests
{
    [Fact]
    public void GroupsBlanksAndKeepsDistinctDisplayValues()
    {
        var result = CellFrequencies.Count(["", " ", "\t", "A", "A", "a", "01", "1"]);
        Assert.Equal(5, result.Length);
        Assert.True(result[0].Blank);
        Assert.True(result[0].Matches("  "));
        Assert.Equal(3, result[0].Count);
        Assert.Equal(2, result[1].Count);
        Assert.False(result[1].Matches("a"));
        Assert.Equal(2, CellFrequencies.Filter(result, "a", false).Length);
        Assert.Single(CellFrequencies.Filter(result, "a", true));
        Assert.Empty(CellFrequencies.Filter(result, "x", false));
    }

    [Fact]
    public void ReportKeepsEachValueOnOneLine()
    {
        var groups = CellFrequencies.Count(["=1\n2\t3", "=1\n2\t3"]);
        Assert.Equal("数量\t显示值\r\n2\t「=1 ↵ 2 3」", CellFrequencies.Report(groups));
    }
}
