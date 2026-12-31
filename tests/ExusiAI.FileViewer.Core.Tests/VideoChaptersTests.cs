using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class VideoChaptersTests
{
    [Fact]
    public void InsertsChronologicallyWithoutDuplicates()
    {
        var times = new List<long> { 100, 300 };
        Assert.Equal(1, VideoChapters.Insert(times, 200, 400));
        Assert.Equal(1, VideoChapters.Insert(times, 200, 400));
        Assert.Equal(new long[] { 100, 200, 300 }, times);
        Assert.Equal(-1, VideoChapters.Insert(times, 400, 400));
        Assert.Equal(-1, VideoChapters.Insert(times, -1, 400));
    }

    [Fact]
    public void FullListStillSelectsExistingMark()
    {
        var times = Enumerable.Range(0, 50).Select(i => (long)i).ToList();
        Assert.Equal(0, VideoChapters.Insert(times, 0, 100));
        Assert.Equal(-1, VideoChapters.Insert(times, 50, 100));
    }
}
