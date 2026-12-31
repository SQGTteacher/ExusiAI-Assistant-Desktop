namespace ExusiAI.FileViewer.Core;

public static class VideoJump
{
    public static long Target(long time, long length, bool ahead, long? start, long? end)
    {
        long min = 0, max = Math.Max(0, length - 1);
        if (start is long a && end is long b && a >= 0 && b > a && b <= length)
        {
            min = a;
            max = b - 1;
        }
        var current = Math.Clamp(time, min, max);
        return ahead ? current + Math.Min(10000, max - current) : Math.Max(min, current - 10000);
    }
}
