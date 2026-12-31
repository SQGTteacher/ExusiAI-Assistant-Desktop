using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class SlideTrailTests
{
    [Fact]
    public void RevisitAndFork()
    {
        List<int> pages = [1, 8, 3];
        int index = SlideTrail.Record(pages, 2, 8, 1);
        Assert.Equal(1, index);
        Assert.Equal(1, SlideTrail.Record(pages, index, 8));
        Assert.Equal(2, SlideTrail.Record(pages, index, 3, 2));
        Assert.Equal(2, SlideTrail.Record(pages, index, 5));
        Assert.Equal(new[] { 1, 8, 5 }, pages);
    }

    [Fact]
    public void KeepsLastHundredVisits()
    {
        var pages = new List<int>();
        int index = -1;
        for (int i = 1; i <= 110; i++) index = SlideTrail.Record(pages, index, i);
        Assert.Equal(99, index);
        Assert.Equal(11, pages[0]);
    }
}
