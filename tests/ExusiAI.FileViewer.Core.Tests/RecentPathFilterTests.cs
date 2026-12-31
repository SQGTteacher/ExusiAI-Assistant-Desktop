using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class RecentPathFilterTests
{
    [Theory]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("课件/高一  PPTX", true)]
    [InlineData("数学 高一", true)]
    [InlineData("数学 高二", false)]
    [InlineData(".pdf", false)]
    public void MatchesAllFragments(string query, bool expected) =>
        Assert.Equal(expected, new RecentPathFilter(query).Matches(@"D:\课件\高一\数学.pptx"));
}
