using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class DuplicateValuesTests
{
    [Fact]
    public void CountsEachRepeatedValueOnce()
    {
        var result = DuplicateValues.Find(["", "", " ", " ", "A", "a", "A", "A", "01", "1", "01", "a "]);
        Assert.Equal(2, result.Count);
        Assert.Contains("A", result);
        Assert.Contains("01", result);
    }

    [Fact]
    public void IgnoresUniqueValues() => Assert.Empty(DuplicateValues.Find(["a", "A", " a", ""]));
}
