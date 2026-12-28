using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ExusiAI.FileViewer.Desktop;

internal sealed partial class TableEditorWindow
{
    private readonly TextBox find = new() { Width = 155, MaxLength = 512, ToolTip = "查找文字，忽略大小写" };
    private readonly TextBox replace = new() { Width = 155, MaxLength = 4096, ToolTip = "替换为，留空即删除" };
    private readonly WrapPanel findBar = new() { Name = "TableFindTools", Visibility = Visibility.Collapsed, Margin = new Thickness(9, 3, 9, 6) };

    private bool FinishEdit() => !busy && grid.CommitEdit(DataGridEditingUnit.Cell, true)
        && grid.CommitEdit(DataGridEditingUnit.Row, true);

    private void EndCell(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit || e.Row.Item is not Line line ||
            e.EditingElement is not TextBox editor) return;
        var column = grid.Columns.IndexOf(e.Column) - 1;
        if (column < 0 || line[column] == editor.Text) return;
        try
        {
            session.SetCell(line.Number - 1, column, editor.Text);
            line[column] = editor.Text;
            UpdateTitle();
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            e.Cancel = true;
            status.Text = ex.Message + " 请修改或按 Esc 取消。";
        }
    }

    private void SelectDataCell(int row, int column, bool focus = true)
    {
        var item = grid.Items[row];
        var field = grid.Columns[column + 1];
        grid.SelectedCells.Clear();
        grid.CurrentCell = new DataGridCellInfo(item, field);
        if (!grid.SelectedCells.Contains(grid.CurrentCell)) grid.SelectedCells.Add(grid.CurrentCell);
        if (!grid.IsLoaded) return;
        grid.ScrollIntoView(item, field);
        if (!focus) return;
        grid.UpdateLayout();
        if (field.GetCellContent(item)?.Parent is DataGridCell cell) cell.Focus();
        else grid.Focus();
    }

    private void EditCell()
    {
        SelectDataCell(Row, Column);
        grid.BeginEdit();
    }

    private void MoveCell(bool across, int step)
    {
        var row = Row;
        var column = Column;
        if (!FinishEdit()) return;
        if (across)
        {
            var index = Math.Clamp(row * session.Width + column + step, 0, grid.Items.Count * session.Width - 1);
            row = index / session.Width;
            column = index % session.Width;
        }
        else row = Math.Clamp(row + step, 0, grid.Items.Count - 1);
        SelectDataCell(row, column);
    }

    private void EditorKey(object sender, KeyEventArgs e)
    {
        if (busy) { e.Handled = true; return; }
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.Control && e.Key is Key.S or Key.F or Key.H)
        {
            e.Handled = true;
            if (!FinishEdit()) return;
            if (e.Key == Key.S) _ = SaveAsync(false);
            else ShowFind();
            return;
        }
        if (findBar.IsKeyboardFocusWithin)
        {
            if (e.Key == Key.Escape) HideFind();
            else if (e.Key == Key.Enter && Keyboard.FocusedElement is TextBox) FindNext();
            else return;
            e.Handled = true;
            return;
        }
        if (grid.IsKeyboardFocusWithin && e.Key == Key.F2 && Keyboard.FocusedElement is not TextBox)
        {
            e.Handled = true;
            EditCell();
            return;
        }
        if (grid.IsKeyboardFocusWithin && mods is ModifierKeys.None or ModifierKeys.Shift &&
            e.Key is Key.Enter or Key.Tab)
        {
            e.Handled = true;
            MoveCell(e.Key == Key.Tab, mods == ModifierKeys.Shift ? -1 : 1);
            return;
        }
        // Text editors own clipboard, deletion and undo until the cell commits.
        if (Keyboard.FocusedElement is TextBox) return;
        if (mods == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.Z: Change(session.Undo); break;
                case Key.Y: Change(session.Redo); break;
                case Key.V: Paste(); break;
                case Key.D: Fill(false, false); break;
                case Key.R: Fill(true, false); break;
                default: return;
            }
        }
        else if (grid.IsKeyboardFocusWithin && e.Key == Key.Delete) ClearSelection();
        else if (e.Key == Key.F3 && find.Text.Length > 0) FindNext();
        else return;
        e.Handled = true;
    }

    internal (int Row, int Column)[] Selection(int limit = 500_000)
    {
        var indices = grid.Columns.Select((field, index) => (field, index))
            .ToDictionary(pair => pair.field, pair => pair.index - 1);
        var cells = grid.SelectedCells.Where(c => c.Item is Line && indices[c.Column] >= 0)
            .Take(limit + 1).Select(c => (((Line)c.Item).Number - 1, indices[c.Column])).ToArray();
        if (cells.Length <= limit) return cells;
        status.Text = $"一次最多操作 {limit:N0} 个数据格，请缩小选区。";
        return [];
    }

    private void ClearSelection()
    {
        var cells = Selection();
        if (cells.Length != 0) Change(() => session.ClearCells(cells));
    }

    private void DeleteSelection(bool columns)
    {
        var cells = Selection();
        if (cells.Length == 0) return;
        var indices = cells.Select(c => columns ? c.Column : c.Row).Distinct().ToArray();
        if (indices.Length > 1 && MessageBox.Show(this,
            $"删除选中单元格所在的 {indices.Length} 整{(columns ? "列" : "行")}？", "批量删除",
            MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        Change(() =>
        {
            if (columns) session.DeleteColumns(indices);
            else session.DeleteRows(indices);
        });
    }

    private void Fill(bool horizontal, bool series)
    {
        var cells = Selection();
        if (cells.Length == 0) return;
        var top = cells.Min(c => c.Row);
        var left = cells.Min(c => c.Column);
        var bottom = cells.Max(c => c.Row);
        var right = cells.Max(c => c.Column);
        if ((bottom - top + 1) * (right - left + 1) != cells.Length)
        {
            status.Text = "请选中连续的矩形区域，包含起始值。";
            return;
        }
        Change(() => session.Fill(top, left, bottom, right, horizontal, series));
    }

    private void BuildFindBar(DockPanel body)
    {
        DockPanel.SetDock(findBar, Dock.Top);
        body.Children.Insert(1, findBar);
        void Command(string label, Action click)
        {
            var button = new Button { Content = label, Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(8, 3, 8, 3) };
            button.Click += (_, _) => { if (FinishEdit()) click(); };
            findBar.Children.Add(button);
        }
        findBar.Children.Add(new TextBlock { Text = "查找 ", VerticalAlignment = VerticalAlignment.Center });
        findBar.Children.Add(find);
        Command("下一处", FindNext);
        findBar.Children.Add(new TextBlock { Text = "   替换为 ", VerticalAlignment = VerticalAlignment.Center });
        findBar.Children.Add(replace);
        Command("替换当前格", () => ReplaceMatches(false));
        Command("全部替换", () => ReplaceMatches(true));
        Command("关闭", HideFind);
    }

    private void ShowFind()
    {
        findBar.Visibility = Visibility.Visible;
        find.Focus();
        find.SelectAll();
    }

    private void HideFind()
    {
        findBar.Visibility = Visibility.Collapsed;
        SelectDataCell(Row, Column);
    }

    private void FindNext()
    {
        if (!FinishEdit()) return;
        var current = (Row, Column);
        (int Row, int Column)? hit = null;
        foreach (var match in session.FindCells(find.Text))
        {
            hit ??= match;
            if (match.CompareTo(current) > 0) { hit = match; break; }
        }
        if (hit is not { } next) { status.Text = "没有匹配项。"; return; }
        SelectDataCell(next.Row, next.Column, !findBar.IsKeyboardFocusWithin);
        status.Text = $"找到第 {next.Row + 1} 行，第 {next.Column + 1} 列。";
    }

    private void ReplaceMatches(bool all)
    {
        if (find.Text.Length == 0) { status.Text = "请输入查找内容。"; return; }
        if (all)
        {
            var count = session.FindCells(find.Text).Count();
            if (count == 0) { status.Text = "没有匹配项。"; return; }
            if (MessageBox.Show(this, $"替换 {count} 个单元格内的所有匹配文字？", "全部替换",
                MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        }
        else if (grid.CurrentCell.Item is not Line line ||
                 !line[Column].Contains(find.Text, StringComparison.OrdinalIgnoreCase))
        {
            FindNext();
            return;
        }
        var row = Row;
        var column = Column;
        try
        {
            var count = session.ReplaceCells(find.Text, replace.Text, all ? null : (row, column));
            Refresh(row, column);
            status.Text = $"已修改 {count} 格。";
        }
        catch (InvalidDataException ex) { Error(ex); }
    }
}
