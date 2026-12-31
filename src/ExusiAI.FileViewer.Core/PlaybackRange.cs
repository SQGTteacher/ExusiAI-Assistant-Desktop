namespace ExusiAI.FileViewer.Core;

public sealed class PlaybackRange
{
    public long? Start { get; private set; }
    public long? End { get; private set; }

    public void Begin(long time)
    {
        Start = time >= 0 ? time : null;
        End = null;
    }

    public bool Finish(long time, long length)
    {
        End = null;
        if (Start is not long start || time < start || time - start < 1000 ||
            length < time || length - time < 1000) return false;
        End = time;
        return true;
    }

    public long? SeekTarget(long time) => End is long end && time >= end ? Start : null;

    public void Reset() => Start = End = null;
}
