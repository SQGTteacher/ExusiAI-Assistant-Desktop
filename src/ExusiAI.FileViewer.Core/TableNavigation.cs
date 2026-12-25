using System.Runtime.CompilerServices;

namespace ExusiAI.FileViewer.Core;

public static class TableNavigation
{
    // Use a separate document so an unsuccessful jump cannot consume the visible reader.
    // After a hit the same iterator continues with the next page, without a second scan.
    public static async IAsyncEnumerable<TabularPage> ReadFromCellAsync(
        FileViewerProviderRegistry providers, string path, string? worksheetName, TableCellAddress cell,
        ViewerOpenOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using var source = await providers.OpenAsync(path, options, cancellationToken).ConfigureAwait(false);
        if (source is not ITabularPreviewDocument table)
            throw new InvalidDataException("文件不再是可读取的表格。");
        if (source is IWorkbookPreviewDocument workbook && worksheetName is not null)
        {
            var index = Array.IndexOf(workbook.WorksheetNames.ToArray(), worksheetName);
            if (index < 0) throw new InvalidDataException("工作表已变化，请重新加载文件。");
            workbook.SelectWorksheet(index);
        }

        var found = false;
        await foreach (var page in table.ReadPagesAsync(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!found)
            {
                if (page.Rows.IsEmpty || page.RowNumber(page.Rows.Length - 1) < cell.Row) continue;
                if (cell.Column <= 0 || page.FindRow(cell.Row) < 0 ||
                    !page.Rows.Any(row => row.Length >= cell.Column)) yield break;
                found = true;
            }
            yield return page;
        }
    }
}
