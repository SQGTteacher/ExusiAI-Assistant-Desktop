using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class LineCleanupTests
{
    [Theory]
    [InlineData("a\r\nA\r\na", true, "a\r\nA")]
    [InlineData("a\nb\na\n", true, "a\nb\n")]
    [InlineData("a\r\n \n\t\rb", false, "a\r\nb")]
    [InlineData("a\n  ", false, "a")]
    [InlineData("\n\t\n", false, "")]
    [InlineData("", true, "")]
    public void PreservesLineBoundaries(string input, bool distinct, string expected) =>
        Assert.Equal(expected, LineCleanup.Apply(input, distinct));
}
