namespace ExusiAI.FileViewer.Core;

public sealed class LessonClock
{
    private readonly TimeProvider clock;
    private long? started;
    private TimeSpan accumulated;

    public LessonClock(TimeProvider? clock = null) => this.clock = clock ?? TimeProvider.System;

    public bool Running => started.HasValue;
    public TimeSpan Elapsed => started is long stamp ? accumulated + clock.GetElapsedTime(stamp) : accumulated;

    public void Toggle()
    {
        if (!Running) started = clock.GetTimestamp();
        else
        {
            accumulated = Elapsed;
            started = null;
        }
    }

    public void Reset()
    {
        started = null;
        accumulated = TimeSpan.Zero;
    }
}
