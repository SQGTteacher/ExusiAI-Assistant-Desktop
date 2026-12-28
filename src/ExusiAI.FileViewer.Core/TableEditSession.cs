using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace ExusiAI.FileViewer.Core;

using Row = ImmutableArray<string>;

/// <summary>Edits source records, never a sorted, filtered or paged projection.</summary>
public sealed partial class TableEditSession
{
    private const int MaxRows = 50_000, MaxColumns = 256, MaxCells = 500_000;
    private const int MaxCharacters = 8_000_000, MaxField = 1_048_576;
    private const int MaxBytes = 32 * 1024 * 1024;
    private const string Limit = "编辑上限为 5 万行、256 列、50 万格、800 万字符，单格最多 1 Mi 字符。";
    private readonly List<ImmutableList<Row>> history = [];
    private int position;
    private ImmutableList<Row> saved;
    private byte[] fingerprint;
    private readonly Encoding encoding;
    private readonly string newline;
    private readonly bool terminated;

    public string FilePath { get; private set; }
    public ImmutableList<Row> Rows => history[position];
    public int Width { get; private set; }
    public bool Dirty => !ReferenceEquals(saved, Rows);
    public bool CanUndo => position > 0;
    public bool CanRedo => position + 1 < history.Count;

    private TableEditSession(string path, byte[] bytes, Encoding format, string text, ImmutableList<Row> rows)
    {
        FilePath = path;
        fingerprint = SHA256.HashData(bytes);
        encoding = format;
        newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : text.Contains('\n') ? "\n" : "\r\n";
        terminated = text.Length == 0 || text[^1] is '\r' or '\n';
        history.Add(saved = rows);
        UpdateWidth();
    }

    private static char Separator(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".csv" => ',',
        ".tsv" => '\t',
        _ => throw new InvalidDataException("请选择 CSV 或 TSV 文件。")
    };

    public static async Task<TableEditSession> OpenAsync(string path, CancellationToken token = default)
    {
        path = Path.GetFullPath(path);
        var delimiter = Separator(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxBytes) throw new InvalidDataException("编辑文件最大 32 MiB。");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        var bom = bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble());
        var format = new UTF8Encoding(bom, true);
        string text;
        try { text = format.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("仅支持编辑 UTF-8 表格，请先转换编码。", ex); }
        if (text.Contains('\0')) throw new InvalidDataException("请先将源文件转换为 UTF-8 文本。");
        var rows = await ParseAsync(text, delimiter, token).ConfigureAwait(false);
        return new(path, bytes, format, text, rows);
    }

    private static async Task<ImmutableList<Row>> ParseAsync(string text, char delimiter, CancellationToken token)
    {
        using var input = new StringReader(text);
        var parser = new CsvRecordParser(input, delimiter, MaxColumns, MaxField, strict: true);
        var records = ImmutableList.CreateBuilder<Row>();
        int cells = 0, chars = 0;
        while (await parser.ReadRecordAsync(token).ConfigureAwait(false) is { } row)
        {
            if (records.Count >= MaxRows || (cells += row.Length) > MaxCells ||
                (chars += row.Sum(v => v.Length)) > MaxCharacters) throw new InvalidDataException(Limit);
            records.Add(row);
        }
        return records.ToImmutable();
    }

    private void UpdateWidth() => Width = Rows.Count == 0 ? 1 : Rows.Max(r => r.Length);

    private void Commit(ImmutableList<Row> next)
    {
        if (ReferenceEquals(next, Rows)) return;
        if (next.Count > MaxRows) throw new InvalidDataException(Limit);
        int cells = 0, chars = 0;
        foreach (var row in next)
        {
            if (row.Length > MaxColumns || (cells += row.Length) > MaxCells) throw new InvalidDataException(Limit);
            foreach (var value in row)
                if (value.Length > MaxField || (chars += value.Length) > MaxCharacters)
                    throw new InvalidDataException(Limit);
        }
        history.RemoveRange(position + 1, history.Count - position - 1);
        history.Add(next);
        if (history.Count > 21) history.RemoveAt(0);
        position = history.Count - 1;
        UpdateWidth();
    }

    public void Undo() { if (CanUndo) { position--; UpdateWidth(); } }
    public void Redo() { if (CanRedo) { position++; UpdateWidth(); } }

    public void SetCell(int row, int column, string value)
    {
        if (value.Contains('\0')) throw new InvalidDataException("单元格不能包含空字符。");
        if (row >= 0 && row < Rows.Count && column >= 0 && column < Rows[row].Length &&
            Rows[row][column] == value) return;
        Put(row, column, ImmutableList.Create(ImmutableArray.Create(value)));
    }

    public async Task PasteAsync(int row, int column, string text)
    {
        if (text.Length > MaxCharacters || text.Contains('\0')) throw new InvalidDataException(Limit);
        var block = await ParseAsync(text, '\t', CancellationToken.None).ConfigureAwait(false);
        if (block.Count != 0) Put(row, column, block);
    }

    private void Put(int row, int column, ImmutableList<Row> block)
    {
        if (row < 0 || row > Rows.Count || column < 0 || column >= MaxColumns ||
            row + block.Count > MaxRows || column + block.Max(r => r.Length) > MaxColumns)
            throw new InvalidDataException(Limit);
        var next = Rows.ToBuilder();
        var cells = Rows.Sum(r => r.Length);
        for (var i = 0; i < block.Count; i++)
        {
            if (row + i == next.Count) next.Add(Row.Empty);
            var line = next[row + i].ToBuilder();
            var end = column + block[i].Length;
            cells += Math.Max(0, end - line.Count);
            if (cells > MaxCells) throw new InvalidDataException(Limit);
            while (line.Count < end) line.Add("");
            for (var j = 0; j < block[i].Length; j++) line[column + j] = block[i][j];
            next[row + i] = line.ToImmutable();
        }
        Commit(next.ToImmutable());
    }

    public void InsertRow(int index) => Commit(Rows.Insert(index, Enumerable.Repeat("", Width).ToImmutableArray()));
    public void DeleteRow(int index) { if (Rows.Count > 0) Commit(Rows.RemoveAt(index)); }

    public void InsertColumn(int index)
    {
        if (index < 0 || index > Width || Width >= MaxColumns ||
            Rows.Sum(r => Math.Max(index, r.Length) + 1) > MaxCells) throw new InvalidDataException(Limit);
        var source = Rows.Count == 0 ? Rows.Add(ImmutableArray.Create("")) : Rows;
        Commit(source.Select(r => r.Length >= index ? r.Insert(index, "") :
            r.AddRange(Enumerable.Repeat("", index + 1 - r.Length))).ToImmutableList());
    }

    public void DeleteColumn(int index)
    {
        if (Width == 1) throw new InvalidDataException("请至少保留一列。");
        Commit(Rows.Select(r => index >= r.Length ? r : r.Length == 1 ?
            ImmutableArray.Create("") : r.RemoveAt(index)).ToImmutableList());
    }

    public async Task SaveAsync(string? destination = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var path = destination is null ? FilePath : Path.GetFullPath(destination);
        var delimiter = Separator(path);
        var original = string.Equals(path, FilePath, StringComparison.OrdinalIgnoreCase);
        var snapshot = Rows;
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await using (var writer = new StreamWriter(output, encoding, 65536))
            {
                for (int i = 0; i < snapshot.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var row = snapshot[i];
                    var line = string.Join(delimiter, row.Select(v => ViewerDocumentExporter.EscapeField(v, delimiter)));
                    // An unterminated empty final record must remain distinguishable from EOF.
                    if (line.Length == 0) line = "\"\"";
                    if (i == 0 && line[0] == '\uFEFF') line = "\"" + row[0] + "\"" + line[row[0].Length..];
                    await writer.WriteAsync(line).ConfigureAwait(false);
                    if (terminated || i + 1 < snapshot.Count) await writer.WriteAsync(newline).ConfigureAwait(false);
                }
            }
            byte[] digest;
            using (var check = File.OpenRead(temp))
                digest = await SHA256.HashDataAsync(check, token).ConfigureAwait(false);
            if (original)
            {
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var current = await SHA256.HashDataAsync(input, token).ConfigureAwait(false);
                if (!fingerprint.SequenceEqual(current))
                    throw new IOException("磁盘文件已被修改。请另存为新文件。");
                token.ThrowIfCancellationRequested();
                File.Replace(temp, path, null);
            }
            else
            {
                token.ThrowIfCancellationRequested();
                File.Move(temp, path);
            }
            FilePath = path;
            fingerprint = digest;
            saved = snapshot;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
