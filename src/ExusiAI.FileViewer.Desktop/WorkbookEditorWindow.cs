using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ExusiAI.FileViewer.Core;
using Microsoft.Win32;

namespace ExusiAI.FileViewer.Desktop;

internal sealed class WorkbookEditorWindow : Window
{
    private readonly WorkbookEdits book;
    private readonly ComboBox sheet = new() { MinWidth = 125, MaxWidth = 260 };
    private readonly TextBox address = new() { Width = 85, ToolTip = "输入单元格地址，例如 B12" };
    private readonly TextBlock note = new() { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
    private readonly DataGrid grid = new()
    {
        IsReadOnly = true, CanUserAddRows = false, AutoGenerateColumns = false,
        SelectionMode = DataGridSelectionMode.Single, EnableRowVirtualization = true
    };
    private bool saving;
    internal string? SavedPath { get; private set; }
    private string Sheet => (string)sheet.SelectedItem;

    internal WorkbookEditorWindow(WorkbookEdits model, string active)
    {
        book = model;
        Title = $"编辑工作簿 · {Path.GetFileName(book.FilePath)}";
        Width = 930;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var body = new DockPanel { Margin = new Thickness(12) };
        Content = body;
        var bar = new WrapPanel();
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(note, Dock.Bottom);
        body.Children.Add(bar);
        body.Children.Add(note);
        body.Children.Add(grid);
        bar.Children.Add(sheet);
        bar.Children.Add(address);
        void Add(string label, Action run)
        {
            var b = new Button { Content = label, Margin = new Thickness(4), Padding = new Thickness(9, 5, 9, 5) };
            b.Click += (_, _) => run();
            bar.Children.Add(b);
        }
        Add("定位", Locate);
        Add("修改单元格", Edit);
        Add("保存并返回", async () => await SaveAsync(false));
        Add("另存为", async () => await SaveAsync(true));
        void Column(string title, string property, DataGridLength width) =>
            grid.Columns.Add(new DataGridTextColumn { Header = title, Binding = new Binding(property), Width = width });
        Column("地址", "Address", 96);
        Column("原始值 / 公式", "Value", new DataGridLength(1, DataGridLengthUnitType.Star));
        Column("只读原因", "Locked", 150);
        grid.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(grid, d) is DataGridRow) Edit();
        };
        grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F2) { e.Handled = true; Edit(); }
        };
        address.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Locate(); } };
        sheet.ItemsSource = book.Names.ToArray();
        sheet.SelectionChanged += (_, _) => { address.Clear(); Refresh(); };
        sheet.SelectedItem = active;
        if (sheet.SelectedIndex < 0) sheet.SelectedIndex = 0;
        Closing += (_, e) =>
        {
            e.Cancel = saving || (SavedPath == null && book.Count > 0 &&
                MessageBox.Show(this, "放弃所有工作表的未保存修改？", "关闭", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes);
        };
    }

    private void Refresh()
    {
        grid.ItemsSource = book.Cells(Sheet).ToArray();
        note.Text = $"共修改 {book.Count} 格 · 双击或 F2 修改已有单元格。日期和百分比显示原始数值。公式缓存需在支持计算的软件中重算。";
    }

    private void Locate()
    {
        var target = address.Text.Trim();
        var item = grid.Items.Cast<WorkbookEdits.Cell>().FirstOrDefault(c =>
            string.Equals(c.Address, target, StringComparison.OrdinalIgnoreCase));
        if (item == null) { note.Text = "当前工作表没有该地址的已存储单元格。"; return; }
        grid.SelectedItem = item;
        grid.ScrollIntoView(item);
    }

    private void Edit()
    {
        if (grid.SelectedItem is not WorkbookEdits.Cell cell) return;
        if (cell.Locked.Length > 0) { note.Text = $"无法修改 {cell.Address}：{cell.Locked}"; return; }
        var dialog = new Window { Owner = this, Title = $"{Sheet} · {cell.Address}", Width = 480, Height = 250,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var body = new DockPanel { Margin = new Thickness(10) };
        dialog.Content = body;
        var number = new CheckBox { Content = "保存为数字（取消则保存为文本）", IsChecked = cell.Numeric };
        var input = new TextBox { Text = cell.Value, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var apply = new Button { Content = "应用到工作簿", Padding = new Thickness(8) };
        DockPanel.SetDock(number, Dock.Top);
        DockPanel.SetDock(apply, Dock.Bottom);
        body.Children.Add(number);
        body.Children.Add(apply);
        body.Children.Add(input);
        apply.Click += (_, _) =>
        {
            try
            {
                book.Set(Sheet, cell.Address, input.Text, number.IsChecked == true);
                dialog.DialogResult = true;
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException or ArgumentException)
            { MessageBox.Show(dialog, ex.Message); }
        };
        if (dialog.ShowDialog() != true) return;
        Refresh();
        address.Text = cell.Address;
        Locate();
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
