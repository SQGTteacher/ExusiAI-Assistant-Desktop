using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class LineOrderingTests
{
    [Theory]
    [InlineData("b\r\na\r\na", false, false, "a\r\na\r\nb")]
    [InlineData("b\na\nc\n", true, false, "c\nb\na\n")]
    [InlineData("b\r\na\nc", false, true, "c\r\na\nb")]
    [InlineData("a\n\nb\n", false, true, "b\n\na\n")]
    [InlineData("", false, false, "")]
    public void KeepsSeparatorsAndDuplicates(string input, bool descending, bool reverse, string result) =>
        Assert.Equal(result, LineOrdering.Apply(input, descending, reverse));
}
