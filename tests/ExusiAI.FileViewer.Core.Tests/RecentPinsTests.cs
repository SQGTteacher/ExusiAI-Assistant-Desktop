using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class RecentPinsTests
{
    private sealed record Entry(string Name, bool Pinned);

    private static Entry[] Change(Entry[] entries, string name, bool value) =>
        RecentPins.Change(entries, name, value, x => x.Name, x => x.Pinned, (x, pin) => x with { Pinned = pin });

    [Fact]
    public void PinsCaseInsensitivelyWithoutChangingOriginal()
    {
        Entry[] items = [new("a", false), new("b", false)];
        var pinned = Change(items, "B", true);
        Assert.Equal(new Entry("b", true), pinned[0]);
        Assert.False(items[1].Pinned);
        Assert.DoesNotContain(Change(pinned, "b", false), item => item.Pinned);
    }

    [Fact]
    public void ReservesSpaceForUnpinnedFiles()
    {
        var items = Enumerable.Range(0, 7).Select(i => new Entry(i.ToString(), i < 6)).ToArray();
        Assert.Throws<InvalidOperationException>(() => Change(items, "6", true));
        Assert.Throws<InvalidOperationException>(() => Change(items, "missing", true));
    }
}
