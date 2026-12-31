namespace ExusiAI.FileViewer.Core;

public sealed record SlideSequence
{
    public int First { get; }
    public int Last { get; }
    public int Seconds { get; }
    public bool Repeat { get; }

    private SlideSequence(int first, int last, int seconds, bool repeat) =>
        (First, Last, Seconds, Repeat) = (first, last, seconds, repeat);

    public static SlideSequence? Create(int count, int first, int last, int seconds, bool repeat) =>
        first < 1 || last < first || last > count || seconds is < 1 or > 3600
            ? null : new SlideSequence(first, last, seconds, repeat);

    public int? Next(int page)
    {
        if (page < First || page > Last) return null;
        if (page < Last) return page + 1;
        return Repeat ? First : null;
    }
}
