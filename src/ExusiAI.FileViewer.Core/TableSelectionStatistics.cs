using System.Globalization;

namespace ExusiAI.FileViewer.Core;

/// <summary>Summarizes plain decimal values from the displayed table cells.</summary>
public readonly record struct TableSelectionStatistics(
    int Count, int NumericCount, decimal? Sum, decimal? Minimum, decimal? Maximum)
{
    public decimal? Average => NumericCount == 0 ? null : Sum / NumericCount;

    public static TableSelectionStatistics Calculate(IEnumerable<string> cells)
    {
        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        var count = 0;
        var numbers = 0;
        decimal? sum = 0m;
        decimal? minimum = null;
        decimal? maximum = null;
        foreach (var cell in cells)
        {
            count++;
            // Avoid locale-dependent grouping and silent rounding of long identifiers.
            var text = cell.AsSpan().Trim();
            if (text.Length is 0 or > 30 || text.Contains('\0') ||
                !decimal.TryParse(text, styles, CultureInfo.InvariantCulture, out var number))
                continue;
            var digits = text.Length - (text[0] is '+' or '-' ? 1 : 0) - (text.Contains('.') ? 1 : 0);
            if (digits > 28) continue;

            numbers++;
            minimum = minimum.HasValue ? Math.Min(minimum.Value, number) : number;
            maximum = maximum.HasValue ? Math.Max(maximum.Value, number) : number;
            if (sum.HasValue)
            {
                try { sum += number; }
                catch (OverflowException) { sum = null; }
            }
        }
        return new(count, numbers, numbers == 0 ? null : sum, minimum, maximum);
    }
}
