using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class LineNumbersTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("甲\r\n \n\t乙\r", "1. 甲\r\n \n2. \t乙\r")]
    [InlineData("1. 旧\n\n新", "1. 1. 旧\n\n2. 新")]
    public void RoundTrips(string input, string expected)
    {
        Assert.Equal(expected, LineNumbers.Apply(input, false));
        Assert.Equal(input, LineNumbers.Apply(expected, true));
    }

    [Fact]
    public void LeavesDecimalsAndDatesAlone() =>
        Assert.Equal("3.14\n2026-12-31\n正文", LineNumbers.Apply("3.14\n2026-12-31\n12. 正文", true));
}
