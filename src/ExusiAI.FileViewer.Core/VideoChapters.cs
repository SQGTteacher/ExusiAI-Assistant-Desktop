namespace ExusiAI.FileViewer.Core;

public static class VideoChapters
{
    public static int Insert(List<long> times, long time, long length)
    {
        if (time < 0 || time >= length) return -1;
        var index = times.BinarySearch(time);
        if (index >= 0) return index;
        if (times.Count >= 50) return -1;
        times.Insert(~index, time);
        return ~index;
    }
}
