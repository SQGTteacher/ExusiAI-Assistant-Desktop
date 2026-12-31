using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class LessonClockTests
{
    private sealed class ManualClock : TimeProvider
    {
        public long Now { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Now;
    }

    [Fact]
    public void ExcludesPausesAndResetsDuringPlayback()
    {
        var source = new ManualClock();
        var clock = new LessonClock(source);
        clock.Toggle();
        source.Now = 65;
        clock.Toggle();
        source.Now = 165;
        Assert.Equal(TimeSpan.FromSeconds(65), clock.Elapsed);
        clock.Toggle();
        source.Now = 170;
        Assert.Equal(TimeSpan.FromSeconds(70), clock.Elapsed);
        clock.Reset();
        Assert.False(clock.Running);
        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
    }
}
