using System.Globalization;

namespace ExusiAI.FileViewer.Core;

/// <summary>One-based cell coordinates shared by search, grid headers and the go-to box.</summary>
public readonly record struct TableCellAddress(long Row, int Column)
{
    public static string ColumnName(int column)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(column);
        Span<char> letters = stackalloc char[7];
        var index = letters.Length;
        while (column > 0)
        {
            column--;
            letters[--index] = (char)('A' + column % 26);
            column /= 26;
        }
        return new string(letters[index..]);
    }

    public override string ToString() => ColumnName(Column) + Row.ToString(CultureInfo.InvariantCulture);

    public static bool TryParse(string? text, out TableCellAddress address)
    {
        address = default;
        var span = text.AsSpan().Trim();
        var i = 0;
        var column = 0;
        while (i < span.Length && char.IsAsciiLetter(span[i]))
        {
            var digit = char.ToUpperInvariant(span[i++]) - 'A' + 1;
            if (column > (int.MaxValue - digit) / 26) return false;
            column = column * 26 + digit;
        }
        if (column == 0 || !long.TryParse(span[i..], NumberStyles.None, CultureInfo.InvariantCulture, out var row)
            || row < 1) return false;
        address = new(row, column);
        return true;
    }
}
