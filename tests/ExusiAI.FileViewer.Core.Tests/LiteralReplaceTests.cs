using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class LiteralReplaceTests
{
    [Theory]
    [InlineData("aaa", "aa", "Z", false, "Za")]
    [InlineData("aA\r\nAa", "a", "b", true, "bA\r\nAb")]
    [InlineData("aA\r\nAa", "a", "", false, "\r\n")]
    [InlineData("x.x", ".", "$1", false, "x$1x")]
    [InlineData("x", "", "a", true, "x")]
    [InlineData("xx", "x", "xx", false, "xxxx")]
    public void ReplacesLiteralNonOverlappingHits(string source, string query, string replacement, bool exact, string expected)
    {
        var hits = LiteralReplace.Find(source, query, exact);
        Assert.Equal(expected, LiteralReplace.Apply(source, hits, query.Length, replacement));
    }

    [Fact]
    public void AppliesBeyondPreviewAndBoundsExpansion()
    {
        string text = new('x', 500);
        var hits = LiteralReplace.Find(text, "x", false);
        Assert.Equal(500, hits.Count);
        Assert.Empty(LiteralReplace.Apply(text, hits, 1, ""));
        Assert.False(LiteralReplace.Fits(2000000, 1, 4096, 2000000));
        Assert.Throws<InvalidOperationException>(() => LiteralReplace.Apply(text, hits, 1, new string('y', 10000)));
    }
}
