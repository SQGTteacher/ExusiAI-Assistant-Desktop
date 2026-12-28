using System.Collections.Immutable;
using System.Globalization;

namespace ExusiAI.FileViewer.Core;

public sealed partial class TableEditSession
{
    public void ClearCells(IEnumerable<(int Row, int Column)> cells)
    {
        var next = Rows.ToBuilder();
        foreach (var group in cells.GroupBy(c => c.Row))
        {
            if ((uint)group.Key >= Rows.Count) continue;
            var row = Rows[group.Key];
            var line = row.ToBuilder();
            foreach (var (_, column) in group)
                if ((uint)column < row.Length) line[column] = "";
            if (!line.SequenceEqual(row)) next[group.Key] = line.ToImmutable();
        }
        Commit(next.ToImmutable());
    }

    public void DeleteRows(IEnumerable<int> indices)
    {
        var removed = indices.ToHashSet();
        if (removed.Count > 0 && Rows.Count > 0)
            Commit(Rows.Where((_, i) => !removed.Contains(i)).ToImmutableList());
    }

    public void DeleteColumns(IEnumerable<int> indices)
    {
        var removed = indices.Where(i => i >= 0 && i < Width).ToHashSet();
        if (removed.Count == 0) return;
        if (removed.Count == Width) throw new InvalidDataException("请至少保留一列。");
        Commit(Rows.Select(row =>
        {
            var kept = row.Where((_, i) => !removed.Contains(i)).ToImmutableArray();
            return kept.IsEmpty ? ImmutableArray.Create("") : kept;
        }).ToImmutableList());
    }

    public IEnumerable<(int Row, int Column)> FindCells(string query)
    {
        if (query.Length == 0) yield break;
        var source = Rows;
        for (var i = 0; i < source.Count; i++)
        {
            var row = source[i];
            for (var j = 0; j < row.Length; j++)
                if (row[j].Contains(query, StringComparison.OrdinalIgnoreCase)) yield return (i, j);
        }
    }

    public int ReplaceCells(string query, string replacement, (int Row, int Column)? only = null)
    {
        if (query.Length == 0 || replacement.Contains('\0')) throw new InvalidDataException("请检查查找与替换内容。");
        var next = Rows.ToBuilder();
        var changed = 0;
        long characters = Rows.Sum(r => r.Sum(v => v.Length));
        for (var i = 0; i < Rows.Count; i++)
        {
            if (only is { } target && target.Row != i) continue;
            var row = Rows[i];
            ImmutableArray<string>.Builder? line = null;
            for (var j = 0; j < row.Length; j++)
            {
                if (only is { } cell && cell.Column != j) continue;
                var value = row[j];
                var index = value.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (index < 0) continue;
                long length = value.Length;
                while (index >= 0)
                {
                    length += replacement.Length - query.Length;
                    if (length > MaxField) throw new InvalidDataException(Limit);
                    index = value.IndexOf(query, index + query.Length, StringComparison.OrdinalIgnoreCase);
                }
                characters += length - value.Length;
                if (characters > MaxCharacters) throw new InvalidDataException(Limit);
                var result = value.Replace(query, replacement, StringComparison.OrdinalIgnoreCase);
                if (result == value) continue;
                line ??= row.ToBuilder();
                line[j] = result;
                changed++;
            }
            if (line is not null) next[i] = line.ToImmutable();
        }
        if (changed > 0) Commit(next.ToImmutable());
        return changed;
    }

    public void Fill(int top, int left, int bottom, int right, bool horizontal, bool series)
    {
        if (top < 0 || left < 0 || bottom >= Rows.Count || right >= Width || top > bottom || left > right)
            throw new InvalidDataException("请选择有效的数据区域。");
        var length = horizontal ? right - left + 1 : bottom - top + 1;
        if (length < (series ? 3 : 2))
            throw new InvalidDataException(series ? "等差填充需要两格数字和至少一个目标格。" : "请沿填充方向选择至少两个单元格。");
        if ((bottom - top + 1) * (right - left + 1) > MaxCells) throw new InvalidDataException(Limit);

        string Read(int row, int col) => col < Rows[row].Length ? Rows[row][col] : "";
        static decimal Seed(string text)
        {
            const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            var token = text.Trim();
            if (token.Count(char.IsAsciiDigit) > 28 ||
                !decimal.TryParse(token, style, CultureInfo.InvariantCulture, out var number))
                throw new InvalidDataException("各行或列的前两格必须为普通十进制数字（最多 28 位）。");
            return number;
        }

        var sequences = new Dictionary<int, (decimal Start, decimal Step)>();
        if (series)
        {
            for (int k = horizontal ? top : left; k <= (horizontal ? bottom : right); k++)
            {
                var first = Seed(horizontal ? Read(k, left) : Read(top, k));
                var second = Seed(horizontal ? Read(k, left + 1) : Read(top + 1, k));
                sequences.Add(k, (first, second - first));
            }
        }
        var next = Rows.ToBuilder();
        var cells = Rows.Sum(row => row.Length);
        for (var i = top; i <= bottom; i++)
        {
            var row = Rows[i];
            var line = row.ToBuilder();
            for (var j = left; j <= right; j++)
            {
                var offset = horizontal ? j - left : i - top;
                if (offset < (series ? 2 : 1)) continue;
                var value = horizontal ? Read(i, left) : Read(top, j);
                if (series)
                {
                    var sequence = sequences[horizontal ? i : j];
                    value = (sequence.Start + sequence.Step * offset).ToString(CultureInfo.InvariantCulture);
                }
                if (value.Length == 0 && j >= line.Count) continue;
                while (line.Count <= j)
                {
                    if (++cells > MaxCells) throw new InvalidDataException(Limit);
                    line.Add("");
                }
                line[j] = value;
            }
            if (!line.SequenceEqual(row)) next[i] = line.ToImmutable();
        }
        Commit(next.ToImmutable());
    }
}
