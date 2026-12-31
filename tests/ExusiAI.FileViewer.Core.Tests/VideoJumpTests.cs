using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class VideoJumpTests
{
    [Theory]
    [InlineData(3000, false, 0)]
    [InlineData(13000, false, 3000)]
    [InlineData(13000, true, 23000)]
    [InlineData(28000, true, 29999)]
    public void ClampsToMedia(long time, bool ahead, long expected) =>
        Assert.Equal(expected, VideoJump.Target(time, 30000, ahead, null, null));

    [Fact]
    public void RespectsOnlyCompleteLoops()
    {
        Assert.Equal(5000L, VideoJump.Target(7000, 30000, false, 5000, 15000));
        Assert.Equal(14999L, VideoJump.Target(7000, 30000, true, 5000, 15000));
        Assert.Equal(0L, VideoJump.Target(7000, 30000, false, 5000, null));
    }
}
