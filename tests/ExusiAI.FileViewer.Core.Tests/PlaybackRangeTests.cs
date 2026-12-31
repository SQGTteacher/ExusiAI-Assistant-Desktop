using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class PlaybackRangeTests
{
    [Fact]
    public void LoopsOnlyWithTwoValidMarks()
    {
        var range = new PlaybackRange();
        Assert.False(range.Finish(3000, 5000));
        range.Begin(2000);
        Assert.False(range.Finish(2999, 5000));
        Assert.False(range.Finish(4001, 5000));
        Assert.True(range.Finish(3000, 5000));
        Assert.Null(range.SeekTarget(2999));
        Assert.Equal(2000L, range.SeekTarget(3000));
        range.Begin(500);
        Assert.Null(range.SeekTarget(4000));
        range.Reset();
        Assert.Null(range.Start);
        Assert.Null(range.End);
    }
}
