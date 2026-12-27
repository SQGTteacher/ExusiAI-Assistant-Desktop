using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class TableSelectionStatisticsTests
{
    [Fact]
    public void MissingGradesDoNotLowerAverage()
    {
        var stats = TableSelectionStatistics.Calculate(["60", "80", "100", "缺考", ""]);
        Assert.Equal(5, stats.Count);
        Assert.Equal(3, stats.NumericCount);
        Assert.Equal(240m, stats.Sum);
        Assert.Equal(80m, stats.Average);
        Assert.Equal(60m, stats.Minimum);
        Assert.Equal(100m, stats.Maximum);
    }

    [Fact]
    public void IncludesZeroDuplicatesAndSignedDecimals()
    {
        var stats = TableSelectionStatistics.Calculate(["  +1.25 ", "-2.5", "0", "1.25"]);
        Assert.Equal(4, stats.NumericCount);
        Assert.Equal(0m, stats.Sum);
        Assert.Equal(0m, stats.Average);
        Assert.Equal(-2.5m, stats.Minimum);
        Assert.Equal(1.25m, stats.Maximum);
    }

    [Fact]
    public void TextAndFormattedCellsDoNotProducePhantomZeroes()
    {
        var stats = TableSelectionStatistics.Calculate(
            [" ", "92.8%", "1,200", "2026-09-01", "1e3", "12\0", new string('9', 29)]);
        Assert.Equal(0, stats.NumericCount);
        Assert.Null(stats.Sum);
        Assert.Null(stats.Average);
        Assert.Null(stats.Minimum);
        Assert.Null(stats.Maximum);
        Assert.Equal(default(TableSelectionStatistics), TableSelectionStatistics.Calculate([]));
    }

    [Fact]
    public void OverflowKeepsCountAndRangeWithoutReturningAPartialSum()
    {
        var stats = TableSelectionStatistics.Calculate(Enumerable.Repeat(new string('9', 28), 10).Append("1"));
        Assert.Equal(11, stats.NumericCount);
        Assert.Null(stats.Sum);
        Assert.Null(stats.Average);
        Assert.Equal(1m, stats.Minimum);
        Assert.Equal(9999999999999999999999999999m, stats.Maximum);
    }
}
