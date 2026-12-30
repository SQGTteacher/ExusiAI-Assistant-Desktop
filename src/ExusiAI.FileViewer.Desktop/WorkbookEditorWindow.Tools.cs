using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Desktop;

internal sealed partial class WorkbookEditorWindow
{
    private readonly TextBlock summary = new() { Margin = new Thickness(8, 0, 8, 0), TextWrapping = TextWrapping.Wrap };
    private bool summaryQueued;

    private void QueueSummary()
    {
        if (summaryQueued) return;
        summaryQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            summaryQueued = false;
            if (current == "" || saving || !IsVisible) return;
            summary.Text = grid.SelectedCells.Count > 50000 ? "选区超过 5 万格，暂停统计"
                : book.SelectionSummary(current, SelectedPositions());
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void ClearSelected()
    {
        try
        {
            if (grid.SelectedCells.Count > 50000) { note.Text = "一次最多清空 5 万格。"; return; }
            var selected = SelectedPositions();
            if (selected.Length == 0) return;
            book.ClearContents(current, selected);
            ShowBlock(Position);
        }
        catch (Exception ex) { note.Text = ex.Message; }
    }

    private void FillSelected(bool right)
    {
        try
        {
            if (grid.SelectedCells.Count > 50000) { note.Text = "一次最多填充 5 万格。"; return; }
            var selected = SelectedPositions();
            if (selected.Length != grid.SelectedCells.Count) { note.Text = "请排除行号列。"; return; }
            book.FillSelection(current, selected, right);
            ShowBlock(Position);
        }
        catch (Exception ex) { note.Text = ex.Message; }
    }
}
