namespace ExusiAI.FileViewer.Core;

public static class LineNumbers
{
    public static string Apply(string input, bool remove)
    {
        var output = new System.Text.StringBuilder(input.Length);
        int count = 0;
        for (int start = 0; start < input.Length;)
        {
            int end = start;
            while (end < input.Length && input[end] is not ('\r' or '\n')) end++;
            int next = end;
            if (next < input.Length && input[next] == '\r') next++;
            if (next < input.Length && input[next] == '\n') next++;
            int first = start;
            if (remove)
            {
                int i = start;
                while (i < end && char.IsAsciiDigit(input[i])) i++;
                if (i > start && i + 1 < end && input[i] == '.' && input[i + 1] == ' ')
                    first = i + 2;
            }
            else if (!input.AsSpan(start, end - start).IsWhiteSpace())
                output.Append(++count).Append(". ");
            output.Append(input, first, next - first);
            start = next;
        }
        return output.ToString();
    }
}
