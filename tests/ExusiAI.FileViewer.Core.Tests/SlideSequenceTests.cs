using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class SlideSequenceTests
{
    [Theory]
    [InlineData(0, 2, 10)]
    [InlineData(3, 2, 10)]
    [InlineData(2, 11, 10)]
    [InlineData(2, 3, 0)]
    [InlineData(2, 3, 3601)]
    public void RejectsInvalidRanges(int first, int last, int seconds) =>
        Assert.Null(SlideSequence.Create(10, first, last, seconds, true));

    [Fact]
    public void LoopsOnlyInsideConfiguredRange()
    {
        var plan = SlideSequence.Create(8, 3, 5, 1, true)!;
        Assert.Null(plan.Next(2));
        Assert.Equal(4, plan.Next(3));
        Assert.Equal(5, plan.Next(4));
        Assert.Equal(3, plan.Next(5));
        Assert.Null(plan.Next(6));
    }

    [Fact]
    public void StopsAtLastAndHandlesSingleSlide()
    {
        Assert.Null(SlideSequence.Create(8, 2, 5, 3600, false)!.Next(5));
        Assert.Null(SlideSequence.Create(1, 1, 1, 1, false)!.Next(1));
        Assert.Equal(1, SlideSequence.Create(1, 1, 1, 1, true)!.Next(1));
    }
}
