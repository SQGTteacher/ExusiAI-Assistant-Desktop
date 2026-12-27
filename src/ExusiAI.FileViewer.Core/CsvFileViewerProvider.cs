using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text;

namespace ExusiAI.FileViewer.Core;

public sealed class CsvFileViewerProvider : IFileViewerProvider
{
    private static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".csv", ".tsv" };
    public string Id => "exusiai.viewer.csv";
    public int Priority => 100;
    public IReadOnlySet<string> SupportedExtensions => Extensions;

    public ValueTask<ViewerDocument> OpenAsync(string filePath, ViewerOpenOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = SafeFileAccess.Inspect(filePath, options);
        ViewerDocument document = new StreamingCsvDocument(info, options);
        return ValueTask.FromResult(document);
    }
}

public sealed class StreamingCsvDocument : ViewerDocument, ITabularPreviewDocument
{
    private readonly FileInfo file;
    private readonly ViewerOpenOptions options;
    private int reading;
    private bool disposed;

    internal StreamingCsvDocument(FileInfo file, ViewerOpenOptions options)
        : base(new(
            file.FullName,
            file.Name,
            file.Extension.Equals(".tsv", StringComparison.OrdinalIgnoreCase) ? "TSV" : "CSV",
            file.Length,
            ViewerCapabilities.Search | ViewerCapabilities.IncrementalRead | ViewerCapabilities.Tabular,
            true,
            ImmutableArray.Create("只读分页预览，支持双引号转义和字段内换行。")))
    {
        this.file = file;
        this.options = options;
    }

    public async IAsyncEnumerable<TabularPage> ReadPagesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Interlocked.Exchange(ref reading, 1) != 0) throw new InvalidOperationException("This document already has an active reader.");
        try
        {
            await using var stream = SafeFileAccess.OpenSequentialRead(file);
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true, bufferSize: 64 * 1024, leaveOpen: false);
            var parser = new CsvRecordParser(reader, Info.FormatName == "TSV" ? '\t' : ',', options.MaximumCsvFieldsPerRow, options.MaximumCsvFieldCharacters);
            var page = ImmutableArray.CreateBuilder<ImmutableArray<string>>(options.CsvRowsPerPage);
            long startRow = 0;
            long row = 0;
            while (await parser.ReadRecordAsync(cancellationToken).ConfigureAwait(false) is { } record)
            {
                page.Add(record);
                row++;
                if (page.Count != options.CsvRowsPerPage) continue;
                yield return new(startRow, page.ToImmutable(), false);
                startRow = row;
                page.Clear();
            }

            yield return new(startRow, page.ToImmutable(), true);
        }
        finally
        {
            Volatile.Write(ref reading, 0);
        }
    }

    public override ValueTask DisposeAsync()
    {
        disposed = true;
        return ValueTask.CompletedTask;
    }
}

internal sealed class CsvRecordParser(TextReader reader, char delimiter, int maximumFields, int maximumFieldCharacters, bool strict = false)
{
    private readonly char[] buffer = new char[8192];
    private int offset;
    private int count;
    private int? pending;

    public async ValueTask<ImmutableArray<string>?> ReadRecordAsync(CancellationToken cancellationToken)
    {
        var fields = ImmutableArray.CreateBuilder<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var hasInput = false;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var value = await ReadCharacterAsync(cancellationToken).ConfigureAwait(false);
            if (value < 0)
            {
                if (inQuotes) throw new FileRejectedException("表格中的引号字段未闭合。");
                if (!hasInput && fields.Count == 0 && field.Length == 0) return null;
                AddField(fields, field);
                return fields.ToImmutable();
            }

            hasInput = true;
            var character = (char)value;
            if (inQuotes)
            {
                if (character != '"')
                {
                    Append(field, character);
                    continue;
                }

                var next = await ReadCharacterAsync(cancellationToken).ConfigureAwait(false);
                if (next == '"')
                {
                    Append(field, '"');
                    continue;
                }

                if (strict && next >= 0 && next != delimiter && next != '\r' && next != '\n')
                    throw new InvalidDataException("引号结束后存在额外字符，无法无损编辑。");
                inQuotes = false;
                pending = next;
                continue;
            }

            switch (character)
            {
                case '"' when field.Length == 0:
                    inQuotes = true;
                    break;
                case var c when c == delimiter:
                    AddField(fields, field);
                    break;
                case '\r':
                    var next = await ReadCharacterAsync(cancellationToken).ConfigureAwait(false);
                    if (next != '\n') pending = next;
                    AddField(fields, field);
                    return fields.ToImmutable();
                case '\n':
                    AddField(fields, field);
                    return fields.ToImmutable();
                case '"' when strict:
                    throw new InvalidDataException("字段内存在未转义的引号，无法无损编辑。");
                default:
                    Append(field, character);
                    break;
            }
        }
    }

    private async ValueTask<int> ReadCharacterAsync(CancellationToken cancellationToken)
    {
        if (pending is { } buffered)
        {
            pending = null;
            return buffered;
        }

        if (offset == count)
        {
            try
            {
                count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
            catch (DecoderFallbackException)
            {
                throw new FileRejectedException("表格编码无效，请转换为 UTF-8 后重试。");
            }
            offset = 0;
            if (count == 0) return -1;
        }
        return buffer[offset++];
    }

    private void AddField(ImmutableArray<string>.Builder fields, StringBuilder field)
    {
        if (fields.Count >= maximumFields) throw new FileRejectedException($"表格每条记录最多允许 {maximumFields:N0} 个字段。");
        fields.Add(field.ToString());
        field.Clear();
    }

    private void Append(StringBuilder field, char character)
    {
        if (field.Length >= maximumFieldCharacters)
            throw new FileRejectedException($"单个字段最多允许 {maximumFieldCharacters:N0} 个字符。");
        field.Append(character);
    }
}
