namespace ExusiAI.FileViewer.Core;

public static class DuplicateValues
{
    public static HashSet<string> Find(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var duplicates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
            if (!string.IsNullOrWhiteSpace(value) && !seen.Add(value)) duplicates.Add(value);
        return duplicates;
    }
}
