using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class RecentHistoryTests
{
    [Fact]
    public void RemovesMatchingPathOnlyAndKeepsOrder()
    {
        string[] entries = [@"C:\A\a.txt", @"C:\B\a.txt", @"c:\a\A.TXT", @"C:\A\b.txt"];
        var kept = RecentHistory.Without(entries, x => x, @"C:\A\a.txt");
        Assert.Equal(new[] { entries[1], entries[3] }, kept);
        Assert.Equal(entries, RecentHistory.Without(entries, x => x, "missing"));
    }
}
