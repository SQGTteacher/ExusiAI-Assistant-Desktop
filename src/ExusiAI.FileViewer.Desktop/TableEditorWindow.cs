using System.Collections.Immutable;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ExusiAI.FileViewer.Core;
using Microsoft.Win32;

namespace ExusiAI.FileViewer.Desktop;

internal sealed partial class TableEditorWindow : Window
{
    private readonly TableEditSession session;
    private readonly DataGrid grid = new()
    {
        IsReadOnly = false, CanUserAddRows = false, CanUserDeleteRows = false,
        CanUserSortColumns = false, CanUserReorderColumns = false, AutoGenerateColumns = false,
        SelectionUnit = DataGridSelectionUnit.Cell, SelectionMode = DataGridSelectionMode.Extended,
        EnableColumnVirtualization = true, EnableRowVirtualization = true,
        HeadersVisibility = DataGridHeadersVisibility.Column, RowHeight = 31,
        ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader
    };
    private readonly TextBlock status = new() { Margin = new Thickness(10, 6, 10, 6) };
    private readonly Button undo;
    private readonly Button redo;
    private bool busy;
    internal bool WroteFile { get; private set; }

    private sealed class Line(int number, ImmutableArray<string> values)
    {
        public int Number => number;
        public string this[int column]
        {
            get => column < values.Length ? values[column] : "";
            set
            {
                if (this[column] == value) return;
                while (values.Length <= column) values = values.Add("");
                values = values.SetItem(column, value);
            }
        }
    }

    public TableEditorWindow(TableEditSession model)
    {
        session = model;
        Width = 980;
        Height = 660;
        MinWidth = 600;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var body = new DockPanel();
        Content = body;
        var bar = new WrapPanel { Name = "TableEditTools", Margin = new Thickness(6) };
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        body.Children.Add(bar);
        body.Children.Add(status);
        body.Children.Add(grid);

        Button Add(string title, Action action)
        {
            var button = new Button { Content = title, Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(3) };
            button.Click += (_, _) => { if (FinishEdit()) action(); };
            bar.Children.Add(button);
            return button;
        }
        Add("保存", async () => await SaveAsync(false));
        Add("另存为", async () => await SaveAsync(true));
        undo = Add("撤销", () => Change(session.Undo));
        redo = Add("重做", () => Change(session.Redo));
        Add("编辑单元格", EditCell);
        Add("粘贴", Paste);
        Add("上插行", () => Change(() => session.InsertRow(Row)));
        Add("下插行", () => Change(() => session.InsertRow(Math.Min(Row + 1, session.Rows.Count))));
        Add("删除行", () => DeleteSelection(false));
        Add("左插列", () => Change(() => session.InsertColumn(Column)));
        Add("右插列", () => Change(() => session.InsertColumn(Column + 1)));
        Add("删除列", () => DeleteSelection(true));
        Add("清空选区", ClearSelection);
        Add("向下填充", () => Fill(false, false));
        Add("向右填充", () => Fill(true, false));
        Add("向下等差", () => Fill(false, true));
        Add("向右等差", () => Fill(true, true));
        Add("查找替换", ShowFind);
        BuildFindBar(body);
        grid.PreparingCellForEdit += (_, e) =>
        {
            if (e.EditingElement is TextBox input)
            {
                input.AcceptsReturn = true;
                input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
        };
        grid.CellEditEnding += EndCell;
        PreviewKeyDown += EditorKey;
        Closing += (_, e) =>
        {
            if (busy || !FinishEdit()) { e.Cancel = true; return; }
            if (!session.Dirty) return;
            var answer = MessageBox.Show(this, "保存表格更改后关闭？选择“否”将放弃未保存的更改。",
                "表格编辑", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            e.Cancel = answer != MessageBoxResult.No;
            if (answer == MessageBoxResult.Yes)
                Dispatcher.InvokeAsync(async () => { if (await SaveAsync(false)) Close(); });
        };
        Refresh(0, 0);
    }

    private int Row => grid.CurrentCell.Item is Line item ? item.Number - 1 : 0;
    private int Column => grid.CurrentCell.Column is { } field ? Math.Max(0, grid.Columns.IndexOf(field) - 1) : 0;

    private void UpdateTitle()
    {
        Title = $"{(session.Dirty ? "* " : "")}{Path.GetFileName(session.FilePath)} · 原表编辑";
        undo.IsEnabled = session.CanUndo;
        redo.IsEnabled = session.CanRedo;
        status.Text = $"{session.Rows.Count:N0} 行 × {session.Width} 列   ·   F2 编辑 · Enter 向下 · Tab 向右 · Delete 清空 · Ctrl+H 替换 · Ctrl+Z / Y 撤销与重做";
    }

    private void Refresh(int row, int column)
    {
        grid.ItemsSource = null;
        if (grid.Columns.Count != session.Width + 1)
        {
            grid.FrozenColumnCount = 0;
            grid.Columns.Clear();
            grid.Columns.Add(new DataGridTextColumn { Header = "#", IsReadOnly = true, Binding = new Binding(nameof(Line.Number)), Width = 70 });
            for (var i = 0; i < session.Width; i++)
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = TableCellAddress.ColumnName(i + 1), Width = 130,
                    Binding = new Binding($"[{i}]") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit }
                });
            grid.FrozenColumnCount = 1;
        }
        var items = session.Rows.Select((values, i) => new Line(i + 1, values)).ToArray();
        if (items.Length == 0) items = [new Line(1, [""])];
        grid.ItemsSource = items;
        var item = items[Math.Min(row, items.Length - 1)];
        var field = grid.Columns[Math.Min(column + 1, session.Width)];
        grid.CurrentCell = new DataGridCellInfo(item, field);
        if (!grid.SelectedCells.Contains(grid.CurrentCell)) grid.SelectedCells.Add(grid.CurrentCell);
        if (grid.IsLoaded) grid.ScrollIntoView(item, field);
        UpdateTitle();
    }

    private void Change(Action change)
    {
        if (busy) return;
        var row = Row;
        var column = Column;
        try { change(); Refresh(row, column); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException) { Error(ex); }
    }

    private void SetBusy(bool value)
    {
        busy = value;
        ((DockPanel)Content).IsEnabled = !value;
    }

    private async void Paste()
    {
        if (busy) return;
        var row = Row;
        var column = Column;
        try
        {
            var text = Clipboard.GetText();
            if (text.Length == 0) return;
            SetBusy(true);
            await Task.Run(() => session.PasteAsync(row, column, text));
            Refresh(row, column);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error(ex); }
        finally { SetBusy(false); }
    }

    private async Task<bool> SaveAsync(bool copy)
    {
        if (busy) return false;
        if (!copy && !session.Dirty) { status.Text = "当前内容已保存。"; return true; }
        string? destination = null;
        if (copy)
        {
            var dialog = new SaveFileDialog { Title = "另存为新文件", Filter = "CSV|*.csv|TSV|*.tsv",
                FilterIndex = Path.GetExtension(session.FilePath).Equals(".tsv", StringComparison.OrdinalIgnoreCase) ? 2 : 1,
                FileName = Path.GetFileNameWithoutExtension(session.FilePath) + "-edited", OverwritePrompt = false };
            if (dialog.ShowDialog(this) != true) return false;
            destination = dialog.FileName;
            if (File.Exists(destination)) { MessageBox.Show(this, "请选择尚不存在的文件名。"); return false; }
        }
        try
        {
            SetBusy(true);
            await Task.Run(() => session.SaveAsync(destination));
            WroteFile = true;
            UpdateTitle();
            status.Text = $"已保存到 {session.FilePath}";
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error(ex); return false; }
        finally { SetBusy(false); }
    }

    private void Error(Exception ex) => MessageBox.Show(this, ex.Message, "表格编辑", MessageBoxButton.OK, MessageBoxImage.Warning);
}
