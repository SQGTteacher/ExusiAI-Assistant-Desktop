namespace ExusiAI.FileViewer.Core;

public static class LineOrdering
{
    public static string Apply(string input, bool descending, bool reverse)
    {
        var lines = new List<string>();
        var breaks = new List<string>();
        for (int start = 0; start < input.Length;)
        {
            int end = start;
            while (end < input.Length && input[end] is not ('\r' or '\n')) end++;
            lines.Add(input[start..end]);
            int next = end;
            if (next < input.Length && input[next] == '\r') next++;
            if (next < input.Length && input[next] == '\n') next++;
            breaks.Add(input[end..next]);
            start = next;
        }
        if (reverse) lines.Reverse();
        else lines = (descending ? lines.OrderDescending(StringComparer.CurrentCulture)
                                 : lines.Order(StringComparer.CurrentCulture)).ToList();
        var output = new System.Text.StringBuilder(input.Length);
        for (int i = 0; i < lines.Count; i++) output.Append(lines[i]).Append(breaks[i]);
        return output.ToString();
    }
}
