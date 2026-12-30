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
}
