using System.Collections.Immutable;

namespace ExusiAI.FileViewer.Core;

public enum ViewerSearchLocationKind
{
    Text,
    Row,
    Slide,
    Page
}

public sealed record ViewerSearchHit(
    ViewerSearchLocationKind Kind,
    long PrimaryIndex,
    int SecondaryIndex,
    string Snippet);

public readonly record struct ViewerSearchOptions(bool MatchCase = false, bool WholeCell = false)
{
    public StringComparison Comparison => MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
}

public static class ViewerSearchService
{
    public static Task<ImmutableArray<ViewerSearchHit>> SearchAsync(
        ViewerDocument document, string query, int maximumResults = 50, CancellationToken cancellationToken = default)
        => SearchWithOptionsAsync(document, query, default, maximumResults, cancellationToken);

    public static async Task<ImmutableArray<ViewerSearchHit>> SearchWithOptionsAsync(
        ViewerDocument document,
        string query,
        ViewerSearchOptions options,
        int maximumResults = 50,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        if (query.Length > 512) throw new ArgumentOutOfRangeException(nameof(query));
        if (maximumResults is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(maximumResults));

        cancellationToken.ThrowIfCancellationRequested();
        return document switch
        {
            IPageTextDocument pages => await SearchPagesAsync(pages, query, options, maximumResults, cancellationToken).ConfigureAwait(false),
            ITextPreviewDocument text => await SearchTextAsync(text, query, options, maximumResults, cancellationToken).ConfigureAwait(false),
            ITabularPreviewDocument table => await SearchTableAsync(table, query, options, maximumResults, cancellationToken).ConfigureAwait(false),
            ISlidePreviewDocument slides => await SearchSlidesAsync(slides, query, options, maximumResults, cancellationToken).ConfigureAwait(false),
            _ => ImmutableArray<ViewerSearchHit>.Empty
        };
    }

    private static async Task<ImmutableArray<ViewerSearchHit>> SearchPagesAsync(
        IPageTextDocument document, string query, ViewerSearchOptions options, int maximumResults, CancellationToken cancellationToken)
    {
        var hits = ImmutableArray.CreateBuilder<ViewerSearchHit>();
        for (var number = 1; number <= document.PageCount; number++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = await document.ReadPageTextAsync(number, cancellationToken).ConfigureAwait(false);
            var start = 0;
            while (start <= text.Length - query.Length)
            {
                var match = text.IndexOf(query, start, options.Comparison);
                if (match < 0) break;
                hits.Add(new(ViewerSearchLocationKind.Page, number, match, CreateSnippet(text, match, query.Length)));
                if (hits.Count >= maximumResults) return hits.ToImmutable();
                start = match + query.Length;
            }
        }
        return hits.ToImmutable();
    }

    private static async Task<ImmutableArray<ViewerSearchHit>> SearchTextAsync(
        ITextPreviewDocument document,
        string query,
        ViewerSearchOptions options,
        int maximumResults,
        CancellationToken cancellationToken)
    {
        var hits = ImmutableArray.CreateBuilder<ViewerSearchHit>();
        // Maintain non-overlapping matches even when the next chunk repeats the previous tail.
        long nextOffset = 0;
        var tail = string.Empty;
        var overlap = Math.Max(0, query.Length - 1);

        await foreach (var chunk in document.ReadChunksAsync(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (chunk.IsFinal) break;

            var combined = tail + chunk.Text;
            var combinedOffset = Math.Max(0, chunk.CharacterOffset - tail.Length);
            var searchFrom = (int)Math.Max(0, nextOffset - combinedOffset);
            while (searchFrom <= combined.Length - query.Length)
            {
                var index = combined.IndexOf(query, searchFrom, options.Comparison);
                if (index < 0) break;

                if (index + query.Length > tail.Length || chunk.CharacterOffset == 0)
                {
                    hits.Add(new(
                        ViewerSearchLocationKind.Text,
                        combinedOffset + index,
                        0,
                        CreateSnippet(combined, index, query.Length)));
                    if (hits.Count >= maximumResults) return hits.ToImmutable();
                }

                searchFrom = index + query.Length;
                nextOffset = combinedOffset + searchFrom;
            }

            tail = overlap == 0
                ? string.Empty
                : combined[^Math.Min(overlap, combined.Length)..];
        }

        return hits.ToImmutable();
    }

    private static async Task<ImmutableArray<ViewerSearchHit>> SearchTableAsync(
        ITabularPreviewDocument document,
        string query,
        ViewerSearchOptions options,
        int maximumResults,
        CancellationToken cancellationToken)
    {
        var hits = ImmutableArray.CreateBuilder<ViewerSearchHit>();
        await foreach (var page in document.ReadPagesAsync(cancellationToken).ConfigureAwait(false))
        {
            for (var rowIndex = 0; rowIndex < page.Rows.Length; rowIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var row = page.Rows[rowIndex];
                for (var column = 0; column < row.Length; column++)
                {
                    var value = row[column];
                    if (options.WholeCell && value.Length != query.Length) continue;
                    var match = value.IndexOf(query, options.Comparison);
                    if (match < 0) continue;

                    hits.Add(new(
                        ViewerSearchLocationKind.Row,
                        page.RowNumber(rowIndex),
                        column + 1,
                        CreateSnippet(value, match, query.Length)));
                    if (hits.Count >= maximumResults) return hits.ToImmutable();
                }
            }
        }

        return hits.ToImmutable();
    }

    private static async Task<ImmutableArray<ViewerSearchHit>> SearchSlidesAsync(
        ISlidePreviewDocument document,
        string query,
        ViewerSearchOptions options,
        int maximumResults,
        CancellationToken cancellationToken)
    {
        var hits = ImmutableArray.CreateBuilder<ViewerSearchHit>();
        for (var slideNumber = 1; slideNumber <= document.SlideCount; slideNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var slide = await document.ReadSlideAsync(slideNumber, cancellationToken).ConfigureAwait(false);
            var match = slide.Text.IndexOf(query, options.Comparison);
            if (match < 0) continue;

            hits.Add(new(
                ViewerSearchLocationKind.Slide,
                slideNumber,
                0,
                CreateSnippet(slide.Text, match, query.Length)));
            if (hits.Count >= maximumResults) break;
        }

        return hits.ToImmutable();
    }

    private static string CreateSnippet(string text, int matchIndex, int matchLength)
    {
        const int context = 28;
        var start = Math.Max(0, matchIndex - context);
        var end = Math.Min(text.Length, matchIndex + matchLength + context);
        var snippet = text[start..end]
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\t", " ", StringComparison.Ordinal)
            .Trim();
        if (start > 0) snippet = "…" + snippet;
        if (end < text.Length) snippet += "…";
        return snippet;
    }
}
