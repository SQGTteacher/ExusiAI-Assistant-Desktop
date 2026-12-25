using System.Collections.Immutable;

namespace ExusiAI.FileViewer.Core;

[Flags]
public enum ViewerCapabilities
{
    None = 0,
    Search = 1,
    IncrementalRead = 2,
    Tabular = 4,
    Slides = 8,
    Edit = 16,
    Save = 32,
    Pages = 64
}

public sealed record ViewerOpenOptions
{
    public static ViewerOpenOptions Default { get; } = new();

    public long MaximumFileBytes { get; init; } = 512L * 1024 * 1024;
    public int TextChunkCharacters { get; init; } = 64 * 1024;
    public int InitialDocumentPages { get; init; } = 20;
    public int PagePrefetchRadius { get; init; } = 10;
    public int ApproximateTextCharactersPerPage { get; init; } = 3_000;
    public int CsvRowsPerPage { get; init; } = 256;
    public int MaximumCsvFieldsPerRow { get; init; } = 16_384;
    public int MaximumCsvFieldCharacters { get; init; } = 1 * 1024 * 1024;
    public bool UseSpreadsheetDisplayValues { get; init; } = true;
    public int SpreadsheetRowsPerPage { get; init; } = 256;
    public int MaximumSpreadsheetColumns { get; init; } = 16_384;
    public int MaximumSpreadsheetSharedStrings { get; init; } = 1_000_000;
    public int MaximumPresentationSlides { get; init; } = 2_000;
    public int MaximumPresentationTextCharactersPerSlide { get; init; } = 2 * 1024 * 1024;
    public int MaximumPresentationImageBytes { get; init; } = 8 * 1024 * 1024;
    public int MaximumPresentationVideoBytes { get; init; } = 64 * 1024 * 1024;
    public int MaximumRichTextBytes { get; init; } = 8 * 1024 * 1024;
    public int MaximumCachedSlides { get; init; } = 4;
    public int MaximumCachedDocumentPages { get; init; } = 3;
    public int PdfRenderWidth { get; init; } = 1280;
    public int MaximumPdfPages { get; init; } = 100_000;
    public int MaximumLegacyWordBytes { get; init; } = 16 * 1024 * 1024;
    public int MaximumLegacyPresentationBytes { get; init; } = 16 * 1024 * 1024;
    public int MaximumLegacyWordCharacters { get; init; } = 16 * 1024 * 1024;
    public int MaximumArchiveEntries { get; init; } = 4096;
    public long MaximumArchiveEntryBytes { get; init; } = 256L * 1024 * 1024;
    public long MaximumArchiveExpandedBytes { get; init; } = 1024L * 1024 * 1024;
    public double MaximumArchiveCompressionRatio { get; init; } = 200;
    public long MaximumXmlCharacters { get; init; } = 64L * 1024 * 1024;

    internal void Validate()
    {
        if (MaximumFileBytes <= 0) throw new ArgumentOutOfRangeException(nameof(MaximumFileBytes));
        if (MaximumLegacyPresentationBytes is < 1 or > 64 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(MaximumLegacyPresentationBytes));
        if (TextChunkCharacters is < 1024 or > 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(TextChunkCharacters));
        if (InitialDocumentPages is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(InitialDocumentPages));
        if (PagePrefetchRadius is < 0 or > 50) throw new ArgumentOutOfRangeException(nameof(PagePrefetchRadius));
        if (ApproximateTextCharactersPerPage is < 500 or > 20_000) throw new ArgumentOutOfRangeException(nameof(ApproximateTextCharactersPerPage));
        if (CsvRowsPerPage is < 1 or > 10_000) throw new ArgumentOutOfRangeException(nameof(CsvRowsPerPage));
        if (MaximumCsvFieldsPerRow is < 1 or > 100_000) throw new ArgumentOutOfRangeException(nameof(MaximumCsvFieldsPerRow));
        if (MaximumCsvFieldCharacters is < 1 or > 16 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(MaximumCsvFieldCharacters));
        if (SpreadsheetRowsPerPage is < 1 or > 10_000) throw new ArgumentOutOfRangeException(nameof(SpreadsheetRowsPerPage));
        if (MaximumSpreadsheetColumns is < 1 or > 16_384) throw new ArgumentOutOfRangeException(nameof(MaximumSpreadsheetColumns));
        if (MaximumSpreadsheetSharedStrings is < 1 or > 10_000_000) throw new ArgumentOutOfRangeException(nameof(MaximumSpreadsheetSharedStrings));
        if (MaximumPresentationSlides is < 1 or > 100_000) throw new ArgumentOutOfRangeException(nameof(MaximumPresentationSlides));
        if (MaximumPresentationTextCharactersPerSlide is < 1 or > 16 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(MaximumPresentationTextCharactersPerSlide));
        if (MaximumPresentationImageBytes is < 1 or > 64 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(MaximumPresentationImageBytes));
        if (MaximumPresentationVideoBytes is < 1 or > 256 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(MaximumPresentationVideoBytes));
        if (MaximumRichTextBytes is < 1 or > 64 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(MaximumRichTextBytes));
        if (MaximumCachedSlides is < 1 or > 128) throw new ArgumentOutOfRangeException(nameof(MaximumCachedSlides));
        if (MaximumCachedDocumentPages is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(MaximumCachedDocumentPages));
        if (PdfRenderWidth is < 640 or > 4096) throw new ArgumentOutOfRangeException(nameof(PdfRenderWidth));
        if (MaximumPdfPages is < 1 or > 1_000_000) throw new ArgumentOutOfRangeException(nameof(MaximumPdfPages));
        if (MaximumLegacyWordBytes is < 1 or > 64 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(MaximumLegacyWordBytes));
        if (MaximumLegacyWordCharacters is < 1 or > 64 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(MaximumLegacyWordCharacters));
        if (MaximumArchiveEntries is < 1 or > 100_000) throw new ArgumentOutOfRangeException(nameof(MaximumArchiveEntries));
        if (MaximumArchiveEntryBytes <= 0) throw new ArgumentOutOfRangeException(nameof(MaximumArchiveEntryBytes));
        if (MaximumArchiveExpandedBytes < MaximumArchiveEntryBytes) throw new ArgumentOutOfRangeException(nameof(MaximumArchiveExpandedBytes));
        if (MaximumArchiveCompressionRatio is < 1 or > 10_000) throw new ArgumentOutOfRangeException(nameof(MaximumArchiveCompressionRatio));
        if (MaximumXmlCharacters <= 0) throw new ArgumentOutOfRangeException(nameof(MaximumXmlCharacters));
    }
}

public sealed record ViewerDocumentInfo(
    string FilePath,
    string DisplayName,
    string FormatName,
    long Length,
    ViewerCapabilities Capabilities,
    bool IsReadOnly,
    ImmutableArray<string> Warnings);

public interface IFileViewerProvider
{
    string Id { get; }
    int Priority { get; }
    IReadOnlySet<string> SupportedExtensions { get; }
    ValueTask<ViewerDocument> OpenAsync(string filePath, ViewerOpenOptions options, CancellationToken cancellationToken);
}

public abstract class ViewerDocument(ViewerDocumentInfo info) : IAsyncDisposable
{
    public ViewerDocumentInfo Info { get; } = info;
    public abstract ValueTask DisposeAsync();
}

public sealed record TextChunk(long CharacterOffset, string Text, bool IsFinal);

public interface ITextPreviewDocument
{
    IAsyncEnumerable<TextChunk> ReadChunksAsync(CancellationToken cancellationToken = default);
}

public enum DocumentPixelFormat
{
    Bgra32
}

public sealed record DocumentPagePreview(
    int PageNumber,
    int Width,
    int Height,
    int Stride,
    DocumentPixelFormat PixelFormat,
    byte[] Pixels,
    string Text);

public interface IPagedPreviewDocument
{
    int PageCount { get; }
    ValueTask<DocumentPagePreview> ReadPageAsync(int pageNumber, CancellationToken cancellationToken = default);
}

public interface IPageTextDocument
{
    int PageCount { get; }
    ValueTask<string> ReadPageTextAsync(int pageNumber, CancellationToken cancellationToken = default);
}

public interface IEditableTextDocument : ITextPreviewDocument
{
    ValueTask SaveTextAsync(
        string text,
        string destinationPath,
        CancellationToken cancellationToken = default);
}

public sealed record RichTextContent(ImmutableArray<byte> Data);

public interface IRichTextPreviewDocument
{
    ValueTask<RichTextContent> ReadAsync(CancellationToken cancellationToken = default);
}

public sealed record TabularPage(long StartRow, ImmutableArray<ImmutableArray<string>> Rows, bool IsFinal)
{
    // StartRow is the zero-based record offset. Sparse worksheets can omit entire source rows.
    public ImmutableArray<long> SourceRows { get; init; }

    public long RowNumber(int index) => SourceRows.IsDefault ? StartRow + index + 1 : SourceRows[index];

    public int FindRow(long number)
    {
        if (!SourceRows.IsDefault)
        {
            var index = SourceRows.BinarySearch(number);
            return index < 0 ? -1 : index;
        }
        return number > StartRow && number - StartRow <= Rows.Length ? (int)(number - StartRow - 1) : -1;
    }
}

public interface ITabularPreviewDocument
{
    IAsyncEnumerable<TabularPage> ReadPagesAsync(CancellationToken cancellationToken = default);
}

public interface IWorkbookPreviewDocument : ITabularPreviewDocument
{
    IReadOnlyList<string> WorksheetNames { get; }
    int ActiveWorksheetIndex { get; }
    void SelectWorksheet(int index);
}

public sealed record SlideElementPreview(
    string Text,
    double X,
    double Y,
    double Width,
    double Height,
    string? FillColor,
    string? TextColor,
    double FontSize,
    bool IsBold,
    SlideShapeKind ShapeKind = SlideShapeKind.Rectangle,
    string? StrokeColor = null,
    double StrokeWidth = 0,
    double Rotation = 0,
    int ZIndex = 0);

public enum SlideShapeKind
{
    Rectangle,
    RoundedRectangle,
    Ellipse,
    Line
}

public sealed record SlideVisualPreview(
    double Width,
    double Height,
    ImmutableArray<SlideElementPreview> Elements,
    ImmutableArray<SlideImagePreview> Images = default,
    ImmutableArray<SlideVideoPreview> Videos = default);

public sealed record SlideVideoPreview(string PartName, double X, double Y, double Width, double Height, int ZIndex);

public interface IEmbeddedVideoDocument
{
    ValueTask<byte[]> ReadVideoAsync(string partName, CancellationToken cancellationToken = default);
}

public sealed record SlideImageCrop(double Left, double Top, double Right, double Bottom);

public sealed record SlideImagePreview(
    ImmutableArray<byte> Data,
    string ContentType,
    double X,
    double Y,
    double Width,
    double Height,
    double Rotation = 0,
    int ZIndex = 0,
    SlideImageCrop? Crop = null,
    bool FlipHorizontal = false,
    bool FlipVertical = false);

public sealed record SlidePreview(
    int SlideNumber,
    string Text,
    bool IsFinal,
    SlideVisualPreview? Visual = null,
    SlideTransitionPreview? Transition = null);

public enum SlideTransitionKind
{
    None,
    Cut,
    Fade,
    Push,
    Wipe,
    Split,
    Cover,
    Uncover,
    RandomBars,
    Shape,
    Wheel,
    Dissolve,
    Zoom,
    Other
}

public sealed record SlideTransitionPreview(
    SlideTransitionKind Kind,
    string? Direction,
    double DurationMilliseconds);

public interface ISlidePreviewDocument
{
    int SlideCount { get; }
    ValueTask<SlidePreview> ReadSlideAsync(int slideNumber, CancellationToken cancellationToken = default);
    IAsyncEnumerable<SlidePreview> ReadSlidesAsync(CancellationToken cancellationToken = default);
}

public sealed class UnsupportedFileFormatException(string extension)
    : NotSupportedException($"No enabled file viewer provider supports '{extension}'.");

public sealed class FileRejectedException(string message) : IOException(message);
