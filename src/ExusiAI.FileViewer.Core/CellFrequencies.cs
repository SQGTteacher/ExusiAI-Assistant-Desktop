namespace ExusiAI.FileViewer.Core;

public static class CellFrequencies
{
    public sealed record Group(string Value, int Count)
    {
        public bool Blank => Value.Length == 0;
        public bool Matches(string text) => Value == Normalize(text);
        public string Label => $"{Count} 格    {(Blank ? "（空白）" : "「" + Value.ReplaceLineEndings(" ↵ ") + "」")}";
    }

    private static string Normalize(string value) => string.IsNullOrWhiteSpace(value) ? "" : value;

    public static Group[] Count(IEnumerable<string> values) =>
        values.GroupBy(Normalize, StringComparer.Ordinal)
            .Select(g => new Group(g.Key, g.Count()))
            .OrderByDescending(g => g.Count).ThenBy(g => g.Value, StringComparer.Ordinal).ToArray();

    public static Group[] Filter(IEnumerable<Group> groups, string query, bool duplicates) =>
        groups.Where(g => (!duplicates || g.Count > 1) &&
            (g.Blank ? "（空白）" : g.Value).Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();

    public static string Report(IEnumerable<Group> groups) =>
        "数量\t显示值\r\n" + string.Join("\r\n", groups.Select(g =>
            $"{g.Count}\t" + (g.Blank ? "（空白）" : "「" + g.Value.ReplaceLineEndings(" ↵ ").Replace('\t', ' ') + "」")));
}
