using System.IO;
using System.Windows;
using System.Xml;
using ExusiAI.FileViewer.Core;
using Microsoft.Win32;

namespace ExusiAI.FileViewer.Desktop;

internal sealed partial class FileViewerPage
{
    internal bool HasFullTable(int count) => tablePreview.FullTable && tablePreview.RowCount == count;

    internal Task RunTableActionAsync(bool export) => WithTableReaderAsync(async () =>
    {
        if (document is not ITabularPreviewDocument || loadCancellation is null ||
            operationCancellation is not null) return;
        var source = document;
        var sheet = source is IWorkbookPreviewDocument current
            ? current.WorksheetNames[current.ActiveWorksheetIndex] : null;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(loadCancellation.Token);
        var token = operation.Token;
        operationCancellation = operation;
        tablePreview.IsEnabled = false;
        loadMoreButton.IsEnabled = false;
        cancelButton.IsEnabled = true;
        UpdateDocumentCommandState();
        try
        {
            if (export)
            {
                var snapshot = tablePreview.Snapshot();
                if (snapshot.Length == 0)
                {
                    status.Text = "当前没有可导出的行。";
                    return;
                }
                var scope = tablePreview.FullTable ? "全表" : "仅已加载行";
                var dialog = new SaveFileDialog
                {
                    Title = $"导出当前视图（{scope}，共 {snapshot.Length:N0} 行，使用显示值）",
                    FileName = Path.GetFileNameWithoutExtension(source.Info.FilePath) + "-result",
                    Filter = "CSV 文件|*.csv|TSV 文件|*.tsv",
                    AddExtension = true, OverwritePrompt = true
                };
                if (dialog.ShowDialog() != true) return;
                var path = dialog.FileName;
                var expected = dialog.FilterIndex == 2 ? ".tsv" : ".csv";
                if (!Path.GetExtension(path).Equals(expected, StringComparison.OrdinalIgnoreCase))
                {
                    status.Text = $"请使用 {expected} 后缀。";
                    return;
                }
                status.Text = "正在导出当前视图…";
                await Task.Run(() => ViewerDocumentExporter.ExportViewAsync(source, snapshot, path, token), token);
                status.Text = $"已导出 {snapshot.Length:N0} 行（{scope}）。";
                return;
            }

            status.Text = "正在从首行读取全表，可取消…";
            var registry = Providers;
            var file = source.Info.FilePath;
            var pages = await Task.Run(async () =>
            {
                await using var fresh = await registry.OpenAsync(file, cancellationToken: token);
                if (fresh is not ITabularPreviewDocument table)
                    throw new InvalidDataException("文件已不再是表格。");
                if (sheet is not null)
                {
                    if (fresh is not IWorkbookPreviewDocument workbook)
                        throw new InvalidDataException("工作簿已变化，请重新打开文件。");
                    var index = Array.IndexOf(workbook.WorksheetNames.ToArray(), sheet);
                    if (index < 0) throw new InvalidDataException("工作表已变化，请重新打开文件。");
                    workbook.SelectWorksheet(index);
                }

                var result = new List<TabularPage>();
                long count = 0, cells = 0, characters = 0;
                await foreach (var page in table.ReadPagesAsync(token))
                {
                    foreach (var row in page.Rows)
                    {
                        token.ThrowIfCancellationRequested();
                        count++;
                        cells += row.Length;
                        foreach (var cell in row) characters += cell.Length;
                        if (count > 100_000 || cells > 2_000_000 || characters > 32_000_000)
                            throw new InvalidDataException("超过全表上限（10 万行、200 万格或 3200 万字符），请继续分页查看。");
                    }
                    result.Add(page);
                }
                return result;
            }, token);

            token.ThrowIfCancellationRequested();
            tablePreview.ReplaceAll(pages);
            loadMoreButton.Visibility = Visibility.Collapsed;
            var previous = tablePages;
            tablePages = null;
            if (previous is not null) await previous.DisposeAsync();
            status.Text = $"全表 {tablePreview.RowCount:N0} 行，排序与筛选已应用。";
        }
        catch (OperationCanceledException)
        {
            status.Text = "操作已取消。";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or XmlException or NotSupportedException or ArgumentException or InvalidOperationException or FileRejectedException)
        {
            status.Text = $"表格操作失败：{ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(operationCancellation, operation)) operationCancellation = null;
            tablePreview.IsEnabled = true;
            loadMoreButton.IsEnabled = tablePages is not null && loadMoreButton.Visibility == Visibility.Visible;
            cancelButton.IsEnabled = searchCancellation is not null;
            UpdateDocumentCommandState();
        }
    });
}
