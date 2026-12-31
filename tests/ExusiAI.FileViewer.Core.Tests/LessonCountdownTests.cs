using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class LessonCountdownTests
{
    [Theory]
    [InlineData(0, 60)]
    [InlineData(500, 60)]
    [InlineData(1000, 59)]
    [InlineData(59999, 1)]
    [InlineData(60000, 0)]
    [InlineData(70000, 0)]
    public void RoundsUpUntilDeadline(int milliseconds, int seconds)
    {
        var elapsed = TimeSpan.FromMilliseconds(milliseconds);
        Assert.Equal(TimeSpan.FromSeconds(seconds), LessonCountdown.Display(TimeSpan.FromMinutes(1), elapsed));
        Assert.Equal(elapsed, LessonCountdown.Display(TimeSpan.Zero, elapsed));
    }
}
