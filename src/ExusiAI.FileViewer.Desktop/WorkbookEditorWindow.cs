using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ExusiAI.FileViewer.Core;
using Microsoft.Win32;

namespace ExusiAI.FileViewer.Desktop;

internal sealed class WorkbookEditorWindow : Window
{
    private readonly WorkbookEdits book;
    private readonly ComboBox sheet = new() { MinWidth = 128, MaxWidth = 220 };
    private readonly ComboBox kind = new() { ItemsSource = new[] { "自动", "文本", "数字" }, SelectedIndex = 0 };
    private readonly TextBox address = new() { Width = 86, ToolTip = "输入地址后回车" };
    private readonly TextBlock note = new() { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
    private readonly DataGrid grid = new()
    {
        CanUserAddRows = false, CanUserDeleteRows = false, AutoGenerateColumns = false,
        CanUserSortColumns = false, CanUserReorderColumns = false, RowHeight = 33,
        SelectionUnit = DataGridSelectionUnit.Cell, EnableColumnVirtualization = true,
        HeadersVisibility = DataGridHeadersVisibility.Column, ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader
    };
    private bool saving;
    private string current = "";
    private const int HeightBlock = 200, WidthBlock = 32;
    internal string? SavedPath { get; private set; }

    private sealed class Slot(WorkbookEdits.Cell cell, WorkbookEdits.Appearance style)
    {
        public string Text { get; set; } = cell.Value;
        public Brush Ink => ColorBrush(style.Ink, Brushes.Black);
        public Brush Fill => ColorBrush(style.Fill, cell.Locked.Length == 0 ? Brushes.White : Brushes.Gainsboro);
        public FontWeight Weight => style.Bold == true ? FontWeights.Bold : FontWeights.Normal;
        public double Points => (style.Size ?? 11) * 4d / 3;
        private static Brush ColorBrush(string? rgb, Brush fallback)
        {
            if (rgb?.Length is not (6 or 8) || !rgb.All(char.IsAsciiHexDigit)) return fallback;
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + rgb[^6..]));
        }
    }

    private sealed class Line(WorkbookEdits model, string name, long number, int first)
    {
        public long Number => number;
        public TableCellAddress At(int index) => new(number, first + index);
        private readonly Dictionary<int, Slot> cache = new();
        public Slot this[int index]
        {
            get
            {
                var key = At(index).ToString();
                if (!cache.TryGetValue(index, out var slot))
                    cache[index] = slot = new Slot(model.Get(name, key), model.Look(name, key));
                return slot;
            }
        }
    }

    internal WorkbookEditorWindow(WorkbookEdits model, string active)
    {
        book = model;
        Title = $"工作簿 · {Path.GetFileName(book.FilePath)}";
        Width = 1080;
        Height = 700;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var body = new DockPanel { Margin = new Thickness(10) };
        Content = body;
        var bar = new WrapPanel();
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(note, Dock.Bottom);
        body.Children.Add(bar);
        body.Children.Add(note);
        body.Children.Add(grid);
        void Add(string label, Action run)
        {
            var b = new Button { Content = label, Margin = new Thickness(3), Padding = new Thickness(8, 4, 8, 4) };
            b.Click += (_, _) => { if (Commit()) run(); };
            bar.Children.Add(b);
        }
        bar.Children.Add(sheet);
        bar.Children.Add(address);
        Add("定位", Locate);
        Add("上页", () => Shift(-HeightBlock, 0));
        Add("下页", () => Shift(HeightBlock, 0));
        Add("左移", () => Shift(0, -WidthBlock));
        Add("右移", () => Shift(0, WidthBlock));
        bar.Children.Add(kind);
        Add("粘贴", Paste);
        Add("撤销", () => History(false));
        Add("重做", () => History(true));
        Add("加粗", () => Format(new(Bold: true)));
        Add("常规", () => Format(new(Bold: false)));
        ComboBox Options(string[] labels)
        {
            var box = new ComboBox { ItemsSource = labels, SelectedIndex = 0, MinWidth = 70 };
            bar.Children.Add(box);
            return box;
        }
        var size = Options(["10", "11", "12", "14", "16", "18"]);
        Add("字号", () => Format(new(Size: int.Parse((string)size.SelectedItem))));
        var palette = Options(["黑", "白", "红", "蓝", "绿", "浅黄", "浅蓝", "浅绿"]);
        string[] colors = ["FF000000", "FFFFFFFF", "FFC02121", "FF185ABC", "FF157448", "FFFFEDAB", "FFD9EAFE", "FFD9F5DC"];
        Add("字色", () => Format(new(Ink: colors[palette.SelectedIndex])));
        Add("底色", () => Format(new(Fill: colors[palette.SelectedIndex])));
        Add("保存并返回", async () => await SaveAsync(false));
        Add("另存为", async () => await SaveAsync(true));
        grid.Columns.Add(new DataGridTextColumn { Header = "#", Width = 75, IsReadOnly = true, Binding = new Binding("Number") });
        for (var i = 0; i < WidthBlock; i++)
        {
            var style = new Style(typeof(TextBlock));
            void Bind(DependencyProperty property, string field) =>
                style.Setters.Add(new Setter(property, new Binding($"[{i}].{field}") { Mode = BindingMode.OneWay }));
            Bind(TextBlock.ForegroundProperty, "Ink");
            Bind(TextBlock.BackgroundProperty, "Fill");
            Bind(TextBlock.FontWeightProperty, "Weight");
            Bind(TextBlock.FontSizeProperty, "Points");
            style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(5, 3, 5, 3)));
            var selected = new DataTrigger { Binding = new Binding("IsSelected")
                { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridCell), 1) }, Value = true };
            selected.Setters.Add(new Setter(TextBlock.BackgroundProperty, Brushes.Transparent));
            selected.Setters.Add(new Setter(TextBlock.ForegroundProperty, SystemColors.HighlightTextBrush));
            style.Triggers.Add(selected);
            grid.Columns.Add(new DataGridTextColumn { Width = 116, ElementStyle = style,
                Binding = new Binding($"[{i}].Text") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit } });
        }
        grid.FrozenColumnCount = 1;
        grid.CurrentCellChanged += (_, _) => { if (grid.CurrentCell.Item is Line) address.Text = Position.ToString(); };
        grid.BeginningEdit += (_, e) =>
        {
            var locked = book.Get(current, Position.ToString()).Locked;
            if (locked != "") { e.Cancel = true; note.Text = locked + "，只读"; }
        };
        grid.PreparingCellForEdit += (_, e) => { if (e.EditingElement is TextBox t) t.AcceptsReturn = true; };
        grid.CellEditEnding += (_, e) =>
        {
            if (e.EditAction != DataGridEditAction.Commit || e.EditingElement is not TextBox input) return;
            var index = grid.Columns.IndexOf(e.Column) - 1;
            var line = (Line)e.Row.Item;
            var key = line.At(index).ToString();
            var before = book.Get(current, key);
            if (before.Value == input.Text && kind.SelectedIndex == 0) return;
            try
            {
                var numeric = kind.SelectedIndex == 2 || (kind.SelectedIndex == 0 && WorkbookEdits.IsNumber(input.Text));
                book.Set(current, key, input.Text, numeric);
                line[index].Text = input.Text;
                Status();
            }
            catch (Exception ex) { note.Text = ex.Message; e.Cancel = true; }
        };
        address.KeyDown += (_, e) => { if (e.Key == Key.Enter && Commit()) Locate(); };
        sheet.ItemsSource = book.Names.ToArray();
        sheet.SelectionChanged += (_, _) =>
        {
            if (sheet.SelectedItem is not string name || name == current) return;
            if (current != "" && !Commit()) { sheet.SelectedItem = current; return; }
            current = name;
            ShowBlock(new(1, 1));
        };
        sheet.SelectedItem = active;
        if (sheet.SelectedIndex < 0) sheet.SelectedIndex = 0;
        PreviewKeyDown += (_, e) =>
        {
            if (saving || Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.S) { e.Handled = true; if (Commit()) _ = SaveAsync(false); return; }
            if (Keyboard.FocusedElement is TextBox || e.Key is not (Key.V or Key.Z or Key.Y)) return;
            e.Handled = true;
            if (!Commit()) return;
            if (e.Key == Key.V) Paste();
            else History(e.Key == Key.Y);
        };
        Closing += (_, e) =>
        {
            e.Cancel = saving || !Commit() || (SavedPath == null && book.Count > 0 &&
                MessageBox.Show(this, "放弃所有工作表的未保存修改？", "关闭", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes);
        };
    }

    private bool Commit() => grid.CommitEdit(DataGridEditingUnit.Cell, true) && grid.CommitEdit(DataGridEditingUnit.Row, true);
    private TableCellAddress Position => grid.CurrentCell.Item is Line line ?
        line.At(Math.Max(0, grid.Columns.IndexOf(grid.CurrentCell.Column) - 1)) : new(1, 1);
    private void Status() => note.Text = $"已修改 {book.Count} 格 · 每区 200 行 × 32 列 · 双击或 F2 编辑 · 显示原始值，公式由 Excel 重算";
    private void Locate()
    {
        if (TableCellAddress.TryParse(address.Text, out var pos) && pos.Row <= 1048576 && pos.Column <= 16384) ShowBlock(pos);
        else note.Text = "请输入有效地址，如 B12。";
    }
    private void Shift(int rows, int cols) => ShowBlock(new(Math.Clamp(Position.Row + rows, 1, 1048576),
        Math.Clamp(Position.Column + cols, 1, 16384)));
    private void ShowBlock(TableCellAddress pos)
    {
        var first = (pos.Column - 1) / WidthBlock * WidthBlock + 1;
        var top = (pos.Row - 1) / HeightBlock * HeightBlock + 1;
        for (int i = 0; i < WidthBlock; i++) grid.Columns[i + 1].Header = TableCellAddress.ColumnName(first + i);
        var lines = Enumerable.Range(0, (int)Math.Min(HeightBlock, 1048577 - top))
            .Select(i => new Line(book, current, top + i, first)).ToArray();
        grid.ItemsSource = lines;
        var item = lines[(int)(pos.Row - top)];
        var col = grid.Columns[pos.Column - first + 1];
        grid.CurrentCell = new DataGridCellInfo(item, col);
        if (!grid.SelectedCells.Contains(grid.CurrentCell)) grid.SelectedCells.Add(grid.CurrentCell);
        if (grid.IsLoaded) grid.ScrollIntoView(item, col);
        address.Text = pos.ToString();
        Status();
    }

    private void History(bool forward)
    {
        if (forward) book.Redo(); else book.Undo();
        ShowBlock(Position);
    }

    private void Format(WorkbookEdits.Appearance patch)
    {
        try
        {
            var cells = grid.SelectedCells.Where(c => c.Item is Line && grid.Columns.IndexOf(c.Column) > 0)
                .Select(c => ((Line)c.Item).At(grid.Columns.IndexOf(c.Column) - 1).ToString()).ToArray();
            book.Format(current, cells, patch);
            var selected = grid.SelectedCells.ToArray();
            ShowBlock(Position);
            grid.SelectedCells.Clear();
            foreach (var item in selected)
            {
                var at = (Line)item.Item;
                var index = (int)((at.Number - 1) % HeightBlock);
                grid.SelectedCells.Add(new DataGridCellInfo(grid.Items[index], item.Column));
            }
        }
        catch (Exception ex) { note.Text = ex.Message; }
    }

    private async void Paste()
    {
        if (saving || grid.CurrentCell.Column == grid.Columns[0]) return;
        var pos = Position;
        try
        {
            var text = Clipboard.GetText();
            saving = true;
            IsEnabled = false;
            await Task.Run(() => book.PasteAsync(current, pos.ToString(), text));
            ShowBlock(pos);
        }
        catch (Exception ex) { note.Text = ex.Message; }
        finally { saving = false; IsEnabled = true; }
    }

    private async Task SaveAsync(bool copy)
    {
        if (saving) return;
        string? target = null;
        if (copy)
        {
            var pick = new SaveFileDialog { Filter = "Excel 工作簿|*.xlsx", FileName = Path.GetFileNameWithoutExtension(book.FilePath) + "-edited.xlsx",
                OverwritePrompt = false };
            if (pick.ShowDialog(this) != true) return;
            target = pick.FileName;
            if (File.Exists(target)) { MessageBox.Show(this, "请选择新文件名。"); return; }
        }
        else if (book.Count == 0) { Close(); return; }
        saving = true;
        IsEnabled = false;
        try
        {
            await Task.Run(() => book.Save(target));
            SavedPath = target ?? book.FilePath;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { note.Text = $"保存失败：{ex.Message}"; }
        finally { saving = false; IsEnabled = true; }
        if (SavedPath != null) Close();
    }
}
