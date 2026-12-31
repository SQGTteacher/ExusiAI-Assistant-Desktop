namespace ExusiAI.FileViewer.Core;

public sealed class LineCleanup
{
    public static string Apply(string input, bool distinct)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var output = new System.Text.StringBuilder(input.Length);
        int lastDelimiter = 0;
        for (int start = 0; start < input.Length;)
        {
            int end = start;
            while (end < input.Length && input[end] is not ('\r' or '\n')) end++;
            var line = input[start..end];
            int next = end;
            if (next < input.Length && input[next] == '\r') next++;
            if (next < input.Length && input[next] == '\n') next++;
            if (distinct ? seen.Add(line) : !string.IsNullOrWhiteSpace(line))
            {
                output.Append(input, start, next - start);
                lastDelimiter = next - end;
            }
            start = next;
        }
        if (input.Length > 0 && input[^1] is not ('\r' or '\n'))
            output.Length -= lastDelimiter;
        return output.ToString();
    }
}
