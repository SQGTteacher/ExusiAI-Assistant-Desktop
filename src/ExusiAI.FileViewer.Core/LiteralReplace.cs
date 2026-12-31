namespace ExusiAI.FileViewer.Core;

public static class LiteralReplace
{
    public static List<int> Find(string input, string query, bool exact)
    {
        var hits = new List<int>();
        if (query.Length == 0) return hits;
        var comparison = exact ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int start = 0;
        while (start < input.Length)
        {
            int index = input.IndexOf(query, start, comparison);
            if (index < 0) break;
            hits.Add(index);
            start = index + query.Length;
        }
        return hits;
    }

    public static bool Fits(int length, int match, int replacement, int count) =>
        length + (long)(replacement - match) * count <= Math.Max(4 * 1024 * 1024, length);

    public static string Apply(string source, IReadOnlyList<int> hits, int matchLength, string replacement)
    {
        if (!Fits(source.Length, matchLength, replacement.Length, hits.Count))
            throw new InvalidOperationException("替换结果过长。");
        var output = new System.Text.StringBuilder();
        int start = 0;
        foreach (var index in hits)
        {
            output.Append(source, start, index - start).Append(replacement);
            start = index + matchLength;
        }
        return output.Append(source, start, source.Length - start).ToString();
    }
}
