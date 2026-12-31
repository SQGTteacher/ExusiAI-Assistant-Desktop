namespace ExusiAI.FileViewer.Core;

public static class LessonCountdown
{
    public static TimeSpan Display(TimeSpan duration, TimeSpan elapsed)
    {
        if (duration == TimeSpan.Zero) return elapsed;
        if (elapsed >= duration) return TimeSpan.Zero;
        return TimeSpan.FromSeconds(Math.Ceiling((duration - elapsed).TotalSeconds));
    }
}
