namespace ExusiAI.FileViewer.Core;

public sealed class RecentPathFilter
{
    private readonly string[] terms;

    public RecentPathFilter(string query) =>
        terms = query.Replace('/', '\\').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    public bool Matches(string path)
    {
        var normalized = path.Replace('/', '\\');
        return terms.All(term => normalized.Contains(term, StringComparison.OrdinalIgnoreCase));
    }
}
