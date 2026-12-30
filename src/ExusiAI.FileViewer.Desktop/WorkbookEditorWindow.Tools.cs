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

    private readonly StackPanel search = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
    private readonly TextBox query = new() { Width = 155, ToolTip = "查找原始内容，含公式原文" };
    private readonly CheckBox exact = new() { Content = "整格" };
    private readonly CheckBox matchCase = new() { Content = "区分大小写" };
    private readonly CheckBox formulas = new() { Content = "含公式原文", IsChecked = true };

    private void SetupSearch(DockPanel body)
    {
        DockPanel.SetDock(search, Dock.Top);
        body.Children.Add(search);
        search.Children.Add(query);
        search.Children.Add(exact);
        search.Children.Add(matchCase);
        search.Children.Add(formulas);
        void ButtonFor(string label, Action action)
        {
            var button = new Button { Content = label, Margin = new Thickness(3), Padding = new Thickness(6, 2, 6, 2) };
            button.Click += (_, _) => action();
            search.Children.Add(button);
        }
        ButtonFor("上一处", () => Find(true));
        ButtonFor("下一处", () => Find(false));
        ButtonFor("关闭查找", CloseSearch);
        PreviewKeyDown += (_, e) =>
        {
            if (saving) return;
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                if (Commit()) OpenSearch();
            }
            else if (search.IsVisible && e.Key == Key.Escape && search.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                CloseSearch();
            }
            else if (e.Key == Key.F3 || (query.IsKeyboardFocused && e.Key == Key.Enter))
            {
                e.Handled = true;
                if (!search.IsVisible) { if (Commit()) OpenSearch(); }
                else Find(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            }
        };
    }

    private void OpenSearch()
    {
        search.Visibility = Visibility.Visible;
        query.Focus();
        query.SelectAll();
    }

    private void CloseSearch()
    {
        search.Visibility = Visibility.Collapsed;
        grid.Focus();
    }

    private void Find(bool previous)
    {
        if (!Commit()) return;
        if (query.Text.Length == 0) { OpenSearch(); return; }
        var result = book.FindNext(current, query.Text, Position, previous,
            exact.IsChecked == true, matchCase.IsChecked == true, formulas.IsChecked == true);
        if (result is not { } at) { note.Text = "当前工作表没有匹配项。"; return; }
        ShowBlock(at, true);
        note.Text = $"找到 {current} · {at}";
    }
}
