using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ExusiAI.FileViewer.Core;
using Microsoft.Win32;

namespace ExusiAI.FileViewer.Desktop;

internal sealed partial class WorkbookEditorWindow : Window
{
    private readonly WorkbookEdits book;
    private readonly Dictionary<string, TableCellAddress> lastPosition = new();
    private TableCellAddress? navigationTarget;
    private readonly ComboBox sheet = new() { Name = "WorkbookSheet", ToolTip = "Ctrl+PageUp / PageDown 切换工作表", MinWidth = 128, MaxWidth = 220 };
    private readonly ComboBox kind = new() { ItemsSource = new[] { "自动", "文本", "数字" }, SelectedIndex = 0 };
    private readonly TextBox address = new() { Name = "WorkbookAddress", Width = 112, ToolTip = "输入 B2:D10 或 课表!B2，回车定位" };
    private readonly TextBlock note = new() { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
    private readonly DataGrid grid = new()
    {
        CanUserAddRows = false, CanUserDeleteRows = false, AutoGenerateColumns = false,
        CanUserSortColumns = false, CanUserReorderColumns = false, CanUserResizeColumns = false, CanUserResizeRows = false, EnableRowVirtualization = true,
        SelectionUnit = DataGridSelectionUnit.Cell, EnableColumnVirtualization = true,
        HeadersVisibility = DataGridHeadersVisibility.Column, ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader
    };
    private readonly TextBox formula = new() { Name = "FormulaInput", Padding = new Thickness(5), MaxLength = 8193,
        ToolTip = "支持 SUM、AVERAGE、MIN、MAX、COUNT、IF、IFERROR、ROUND、SUMIF、COUNTIF。\n例如 =COUNTIF(A1:A30,\"一班*\") 或 =IF(A1>=60,ROUND(A1,1),0)\n跨表求和示例 =SUM('期中 成绩'!B2:B40)\nF4 切换引用，回车应用，Esc 取消。清空原公式可删除。" };
    private bool updatingFormula, pendingFormula;
    private string formulaAddress = "";
    private bool saving;
    private string current = "";
    private const int HeightBlock = 200, WidthBlock = 32;
    internal string? SavedPath { get; private set; }

    private sealed class Slot(WorkbookEdits.Cell cell, WorkbookEdits.Appearance style) : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public string Text { get; set; } = cell.Value;
        public void Update(string value)
        {
            Text = value;
            PropertyChanged?.Invoke(this, new(nameof(Text)));
        }
        public Brush Ink => ColorBrush(style.Ink, Brushes.Black);
        public Brush Fill => ColorBrush(style.Fill, cell.Locked.Length == 0 ? Brushes.White : Brushes.Gainsboro);
        public FontWeight Weight => style.Bold == true ? FontWeights.Bold : FontWeights.Normal;
        public FontFamily Face => new(string.IsNullOrWhiteSpace(style.Family) ? "Segoe UI" : style.Family);
        public TextAlignment Alignment => style.Align switch { "right" => TextAlignment.Right, "center" => TextAlignment.Center, _ => TextAlignment.Left };
        public Brush Edge => style.Border == true ? Brushes.Black : Brushes.Transparent;
        public double Points => (style.Size ?? 11) * 4d / 3;
        private static Brush ColorBrush(string? rgb, Brush fallback)
        {
            if (rgb?.Length is not (6 or 8) || !rgb.All(char.IsAsciiHexDigit)) return fallback;
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + rgb[^6..]));
        }
    }

    private sealed class Line(WorkbookEdits model, string name, long number, Func<int> origin, Func<string, string, string> render)
    {
        public long Number => number;
        public TableCellAddress At(int index) => new(number, origin() + index);
        private readonly Dictionary<int, Slot> cache = new();
        public void Recalculate()
        {
            foreach (var (index, slot) in cache)
            {
                var key = new TableCellAddress(number, index).ToString();
                if (model.Get(name, key).Locked == "公式") slot.Update(render(name, key));
            }
        }
        public Slot this[int index]
        {
            get
            {
                var key = new TableCellAddress(number, index).ToString();
                if (!cache.TryGetValue(index, out var slot))
                {
                    cache[index] = slot = new Slot(model.Get(name, key), model.Look(name, key));
                    slot.Text = render(name, key);
                }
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
        DockPanel.SetDock(summary, Dock.Bottom);
        body.Children.Add(summary);
        grid.SelectedCellsChanged += (_, _) => QueueSummary();
        var fx = new DockPanel { Margin = new Thickness(3) };
        DockPanel.SetDock(fx, Dock.Top);
        fx.Children.Add(new TextBlock { Text = "ƒx  ", FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        var apply = new Button { Content = "应用公式", Padding = new Thickness(10, 3, 10, 3) };
        DockPanel.SetDock(apply, Dock.Right);
        fx.Children.Add(apply);
        string[] templates = ["SUM(A1:A10)", "AVERAGE(A1:A10)", "COUNT(A1:A10)", "MIN(A1:A10)", "MAX(A1:A10)",
            "IF(A1>=60,1,0)", "IFERROR(A1/B1,0)", "ROUND(A1,2)", "COUNTIF(A1:A10,\">=60\")", "SUMIF(A1:A10,\">=60\",B1:B10)"];
        var functions = new ComboBox
        {
            ItemsSource = templates.Select(s => s.Split('(')[0]).ToArray(), SelectedIndex = 0, MinWidth = 100
        };
        var insert = new Button { Content = "插入函数", Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(3, 0, 6, 0) };
        insert.Click += (_, _) =>
        {
            if (!grid.CommitEdit(DataGridEditingUnit.Cell, true) || !grid.CommitEdit(DataGridEditingUnit.Row, true)) return;
            if (formula.IsReadOnly || functions.SelectedIndex < 0) return;
            var template = templates[functions.SelectedIndex];
            bool replace = !formula.Text.StartsWith('=') || formula.SelectionLength == formula.Text.Length;
            if (replace) formula.SelectAll();
            else if (formula.SelectionStart == 0) formula.Select(1, 0);
            var fragment = replace ? "=" + template : template;
            var start = formula.SelectionStart;
            if (formula.Text.Length - formula.SelectionLength + fragment.Length > formula.MaxLength)
            { note.Text = "插入后公式过长"; return; }
            // Pin the pending draft to its address before focus changes can move CurrentCell.
            formula.Text = formula.Text.Remove(start, formula.SelectionLength).Insert(start, fragment);
            if (IsActive) formula.Focus();
            int argument = fragment.IndexOf('(') + 1;
            formula.Select(start + argument, template.Contains("A1:A10", StringComparison.Ordinal) ? 6 : 2);
            note.Text = "替换选中的参数，F4 切换单格引用，回车应用，Esc 取消。";
        };
        fx.Children.Add(functions);
        fx.Children.Add(insert);
        fx.Children.Add(formula);
        body.Children.Add(fx);
        SetupSearch(body);
        body.Children.Add(grid);
        formula.TextChanged += (_, _) => { if (!updatingFormula) pendingFormula = true; };
        formula.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F4 && Keyboard.Modifiers == ModifierKeys.None && !formula.IsReadOnly)
            {
                e.Handled = true;
                if (WorkbookEdits.CycleReference(formula.Text, formula.SelectionStart, formula.SelectionLength) is { } edit)
                {
                    if (edit.Text.Length > formula.MaxLength) { note.Text = "公式过长"; return; }
                    formula.Select(edit.Start, formula.Text.Length - edit.Text.Length + edit.Length);
                    formula.SelectedText = edit.Text.Substring(edit.Start, edit.Length);
                    formula.Select(edit.Start, edit.Length);
                }
                else note.Text = "请把光标放在单个引用中或选中它，如 A1。";
            }
            if (e.Key == Key.Escape) { e.Handled = true; ReadFormula(); }
            if (e.Key == Key.Enter) { e.Handled = true; ConfirmFormula(); }
        };
        apply.Click += (_, _) => ConfirmFormula();
        formula.PreviewGotKeyboardFocus += (_, e) =>
        {
            if (!grid.CommitEdit(DataGridEditingUnit.Cell, true) || !grid.CommitEdit(DataGridEditingUnit.Row, true))
                e.Handled = true;
        };
        grid.PreviewGotKeyboardFocus += (_, e) => { if (pendingFormula && !ApplyFormula()) e.Handled = true; };
        Button Add(string label, Action run)
        {
            var b = new Button { Content = label, Margin = new Thickness(3), Padding = new Thickness(8, 4, 8, 4) };
            b.Click += (_, _) => { if (Commit()) run(); };
            bar.Children.Add(b);
            return b;
        }
        bar.Children.Add(sheet);
        bar.Children.Add(address);
        Add("定位", Locate);
        Add("查找替换", OpenSearch);
        formulaMode = Add("显示公式", ToggleFormulas);
        Add("上页", () => Shift(-HeightBlock, 0));
        Add("下页", () => Shift(HeightBlock, 0));
        Add("左移", () => Shift(0, -WidthBlock));
        Add("右移", () => Shift(0, WidthBlock));
        bar.Children.Add(kind);
        Add("粘贴", Paste);
        Add("转置复制", CopyTransposed);
        Add("导出选区 CSV", ExportCsv);
        Add("选中重复值", SelectDuplicates);
        Add("选区分析", AnalyzeSelection);
        Add("清空内容", ClearSelected);
        Add("向下填充", () => FillSelected(false));
        Add("向右填充", () => FillSelected(true));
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
        var family = Options(Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(f => f).ToArray());
        family.MaxWidth = 155;
        family.SelectedItem = "Arial";
        Add("字体", () => { if (family.SelectedItem is string face) Format(new(Family: face)); });
        Add("左对齐", () => Format(new(Align: "left")));
        Add("居中", () => Format(new(Align: "center")));
        Add("右对齐", () => Format(new(Align: "right")));
        Add("全边框", () => Format(new(Border: true)));
        Add("清除边框", () => Format(new(Border: false)));
        var dimension = new TextBox { Width = 52, Text = "20", ToolTip = "列宽（字符）或行高（磅）" };
        bar.Children.Add(dimension);
        Add("列宽", () => SetSize(true, dimension.Text));
        Add("行高", () => SetSize(false, dimension.Text));
        Add("合并单元格", () => ChangeMerge(false));
        Add("拆分单元格", () => ChangeMerge(true));
        Add("保存并返回", async () => await SaveAsync(false));
        Add("另存为", async () => await SaveAsync(true));
        grid.Columns.Add(new DataGridTextColumn { Header = "#", Width = 75, IsReadOnly = true, Binding = new Binding("Number") });
        WireLayout();
        grid.FrozenColumnCount = 1;
        grid.PreviewKeyDown += (_, e) =>
        {
            if (saving || Keyboard.FocusedElement is TextBox) return;
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Oem3)
            {
                e.Handled = true;
                if (!e.IsRepeat && Commit()) ToggleFormulas();
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.D or Key.R)
            {
                e.Handled = true;
                if (!e.IsRepeat && Commit()) FillSelected(e.Key == Key.R);
                return;
            }
            if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                if (!e.IsRepeat && Commit()) ClearSelected();
            }
        };
        grid.CurrentCellChanged += (_, _) => { if (grid.CurrentCell.Item is Line && !pendingFormula) { address.Text = Position.ToString(); ReadFormula(); } };
        grid.BeginningEdit += (_, e) =>
        {
            var locked = book.Get(current, Position.ToString()).Locked;
            if (locked != "") { e.Cancel = true; note.Text = locked == "公式" ? "请在上方公式栏编辑普通公式。" : locked + "，只读"; }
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
                if (kind.SelectedIndex == 0 && input.Text.StartsWith('='))
                    book.SetFormula(current, key, input.Text);
                else
                    book.Set(current, key, input.Text, numeric);
                line[first + index].Update(RenderValue(current, key));
                foreach (var row in lines) row.Recalculate();
                ReadFormula();
                overlay?.InvalidateVisual();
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
            if (current != "" && grid.CurrentCell.Item is Line) lastPosition[current] = Position;
            current = name;
            ShowBlock(navigationTarget ?? lastPosition.GetValueOrDefault(name, new TableCellAddress(1, 1)), true);
        };
        sheet.SelectedItem = active;
        if (sheet.SelectedIndex < 0) sheet.SelectedIndex = 0;
        PreviewKeyDown += (_, e) =>
        {
            if (saving || Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key is Key.PageUp or Key.PageDown)
            {
                e.Handled = true;
                if (!e.IsRepeat && Commit())
                    sheet.SelectedIndex = Math.Clamp(sheet.SelectedIndex + (e.Key == Key.PageUp ? -1 : 1), 0, sheet.Items.Count - 1);
                return;
            }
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

    private void ReadFormula()
    {
        if (current == "") return;
        formulaAddress = Position.ToString();
        updatingFormula = true;
        formula.Text = book.Get(current, formulaAddress).Value;
        formula.IsReadOnly = grid.CurrentCell.Item is not Line || grid.Columns.IndexOf(grid.CurrentCell.Column) < 1 ||
            !book.CanEditFormula(current, formulaAddress);
        updatingFormula = pendingFormula = false;
    }

    private void ConfirmFormula()
    {
        if (!pendingFormula || !TableCellAddress.TryParse(formulaAddress, out var target)) return;
        if (!Commit()) return;
        // The previous grid editor may still own keyboard focus during a layout pass.
        // Rebuild the selection from the actual write target, not the focused row.
        ShowBlock(target);
    }

    private bool ApplyFormula()
    {
        if (!pendingFormula) return true;
        try
        {
            book.SetFormula(current, formulaAddress, formula.Text);
            pendingFormula = false;
            foreach (var row in lines) row.Recalculate();
            if (TableCellAddress.TryParse(formulaAddress, out var at))
                lines[(int)(at.Row - top)][at.Column].Update(RenderValue(current, formulaAddress));
            overlay?.InvalidateVisual();
            ReadFormula();
            Status();
            return true;
        }
        catch (Exception ex) { note.Text = $"{formulaAddress} · {ex.Message} 按 Esc 取消。"; return false; }
    }

    private bool Commit() => ApplyFormula() && grid.CommitEdit(DataGridEditingUnit.Cell, true) && grid.CommitEdit(DataGridEditingUnit.Row, true);
    private TableCellAddress Position => grid.CurrentCell.Item is Line line ?
        line.At(Math.Max(0, grid.Columns.IndexOf(grid.CurrentCell.Column) - 1)) : new(Math.Max(1, top), Math.Max(1, first));
    private void Status()
    {
        QueueSummary();
        note.Text = $"已修改 {book.Count} 项 · 选区内按 Alt 拖动填充 · 双击或 F2 编辑 · ƒx 输入 =SUM(A1:A5) 后回车 · Esc 取消";
    }
    private void Locate()
    {
        try
        {
            var (name, a, b) = book.NavigationTarget(current, address.Text);
            if (name == current) ShowBlock(a, true);
            else
            {
                navigationTarget = a;
                try { sheet.SelectedItem = name; }
                finally { navigationTarget = null; }
                if (name != current) return;
            }
            if (a == b) return;
            AppendRows((int)(b.Row - top + 1) - lines.Count);
            AppendColumns(b.Column - first + 2 - grid.Columns.Count);
            grid.SelectedCells.Clear();
            for (long r = a.Row; r <= b.Row; r++)
            for (int c = a.Column; c <= b.Column; c++)
                grid.SelectedCells.Add(new DataGridCellInfo(lines[(int)(r - top)], grid.Columns[c - first + 1]));
            address.Text = $"{a}:{b}";
        }
        catch (Exception ex) { note.Text = ex.Message; }
    }
    private void Shift(int rows, int cols) => ShowBlock(new(Math.Clamp(Position.Row + rows, 1, 1048576),
        Math.Clamp(Position.Column + cols, 1, 16384)), true);
    private void ShowBlock(TableCellAddress pos, bool jump = false)
    {
        overlay?.InvalidateVisual();
        if (jump)
        {
            first = Math.Max(1, (pos.Column - 1) / WidthBlock * WidthBlock + 1 - WidthBlock);
            top = Math.Max(1, (pos.Row - 1) / HeightBlock * HeightBlock + 1 - HeightBlock);
            grid.ItemsSource = null;
            while (grid.Columns.Count > 1) grid.Columns.RemoveAt(grid.Columns.Count - 1);
            AppendColumns(Math.Max(WidthBlock, pos.Column - first + 8));
        }
        else for (int i = 1; i < grid.Columns.Count; i++) grid.Columns[i].Width = ColumnPixels(first + i - 1);
        var count = jump ? Math.Max(HeightBlock, (int)(pos.Row - top) + 24) : lines.Count;
        lines = new();
        AppendRows(count);
        grid.ItemsSource = lines;
        var item = lines[(int)(pos.Row - top)];
        var col = grid.Columns[pos.Column - first + 1];
        grid.CurrentCell = new DataGridCellInfo(item, col);
        if (!grid.SelectedCells.Contains(grid.CurrentCell)) grid.SelectedCells.Add(grid.CurrentCell);
        if (grid.IsLoaded) grid.ScrollIntoView(item, col);
        ReadFormula();
        address.Text = pos.ToString();
        Status();
    }

    private void History(bool forward)
    {
        if (forward) book.Redo(); else book.Undo();
        ShowBlock(Position);
    }

    private void ChangeMerge(bool split)
    {
        try
        {
            if (split)
            {
                if (grid.CurrentCell.Item is not Line || grid.Columns.IndexOf(grid.CurrentCell.Column) < 1)
                    throw new InvalidOperationException("请点击合并区域内的单元格。");
                var position = Position;
                book.Unmerge(current, position);
                ShowBlock(position);
                return;
            }

            var cells = SelectedPositions();
            if (cells.Length < 2 || cells.Length != grid.SelectedCells.Count)
                throw new InvalidOperationException("请选择至少两个数据单元格，不含行号。");
            var start = new TableCellAddress(cells.Min(c => c.Row), cells.Min(c => c.Column));
            var end = new TableCellAddress(cells.Max(c => c.Row), cells.Max(c => c.Column));
            if ((end.Row - start.Row + 1) * (end.Column - start.Column + 1) != cells.Length)
                throw new InvalidOperationException("请选择连续矩形区域。");
            book.Merge(current, start, end);
            ShowBlock(start);
        }
        catch (Exception ex) { note.Text = ex.Message; }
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
                var index = (int)(at.Number - top);
                grid.SelectedCells.Add(new DataGridCellInfo(grid.Items[index], item.Column));
            }
        }
        catch (Exception ex) { note.Text = ex.Message; }
    }

    private void SelectDuplicates()
    {
        if (grid.SelectedCells.Count is < 2 or > 5000)
        {
            note.Text = "请选择 2 至 5000 个数据单元格。";
            return;
        }
        try
        {
            var cells = grid.SelectedCells.ToArray();
            var values = new List<string>(cells.Length);
            foreach (var cell in cells)
            {
                var column = grid.Columns.IndexOf(cell.Column);
                if (column < 1 || cell.Item is not Line line)
                {
                    note.Text = "请排除行号列。";
                    return;
                }
                values.Add(RenderValue(current, line.At(column - 1).ToString()));
            }
            var duplicates = DuplicateValues.Find(values);
            if (duplicates.Count == 0) { note.Text = "选区内没有重复的非空显示值。"; return; }
            var matches = cells.Where((_, i) => duplicates.Contains(values[i])).ToArray();
            grid.CurrentCell = matches[0];
            grid.SelectedCells.Clear();
            foreach (var match in matches) grid.SelectedCells.Add(match);
            grid.ScrollIntoView(matches[0].Item, matches[0].Column);
            note.Text = $"已选中 {duplicates.Count} 组共 {matches.Length} 格，按显示值精确匹配，忽略空白。";
        }
        catch (Exception ex) { note.Text = ex.Message; }
    }

    private async void ExportCsv()
    {
        if (saving) return;
        try
        {
            if (grid.SelectedCells.Count is < 1 or > 50000)
                throw new InvalidOperationException("请选择 1 至 50000 个数据单元格。");
            var cells = new Dictionary<(long, int), string>();
            foreach (var cell in grid.SelectedCells)
            {
                var index = grid.Columns.IndexOf(cell.Column);
                if (index < 1 || cell.Item is not Line line)
                    throw new InvalidOperationException("请排除行号。");
                var at = line.At(index - 1);
                cells.Add((at.Row, at.Column), RenderValue(current, at.ToString()));
            }
            var csv = SelectionCsv.Encode(cells);
            var dialog = new SaveFileDialog
            {
                Filter = "CSV 文件|*.csv", DefaultExt = ".csv",
                FileName = Path.GetFileNameWithoutExtension(book.FilePath) + "-选区.csv",
                Title = "导出显示值（疑似公式的文本会添加单引号）"
            };
            if (dialog.ShowDialog(this) != true) return;
            var path = dialog.FileName;
            if (!string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请使用 .csv 扩展名。");
            saving = true;
            IsEnabled = false;
            var temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
            try
            {
                await File.WriteAllTextAsync(temp, csv, new System.Text.UTF8Encoding(true));
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
            note.Text = $"已导出 {cells.Count} 格到 {path}";
        }
        catch (Exception ex) { note.Text = ex.Message; }
        finally { saving = false; IsEnabled = true; }
    }

    private void CopyTransposed()
    {
        try
        {
            var selection = new Dictionary<(long Row, int Column), string>();
            foreach (var cell in grid.SelectedCells)
            {
                var index = grid.Columns.IndexOf(cell.Column);
                if (index < 1 || cell.Item is not Line line)
                    throw new InvalidOperationException("请选择数据区域，不含行号。");
                var at = line.At(index - 1);
                selection.Add((at.Row, at.Column), RenderValue(current, at.ToString()));
            }
            var text = TransposedTable.Copy(selection);
            Clipboard.SetText(text);
            note.Text = $"已转置复制 {selection.Count} 个单元格（当前显示值）。";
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
        finally { saving = false; IsEnabled = true; QueueSummary(); }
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
        finally { saving = false; IsEnabled = true; QueueSummary(); }
        if (SavedPath != null) Close();
    }
}
