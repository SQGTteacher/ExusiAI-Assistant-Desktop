using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Desktop;

/// <summary>Read-only grid. Bound the number of WPF columns independently of worksheet width.</summary>
internal sealed partial class TablePreviewGrid : DockPanel
{
    private const int GroupSize = 64;
    private ObservableCollection<GridRow> rows = [];
    private readonly DataGrid grid = new()
    {
        IsReadOnly = true,
        AutoGenerateColumns = false,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        CanUserReorderColumns = false,
        CanUserSortColumns = false,
        CanUserResizeRows = false,
        EnableRowVirtualization = true,
        EnableColumnVirtualization = true,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        SelectionUnit = DataGridSelectionUnit.Cell,
        SelectionMode = DataGridSelectionMode.Extended,
        ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent
    };
    private readonly TextBlock address = new() { MinWidth = 72, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox value = new()
    {
        IsReadOnly = true,
        MaxHeight = 86,
        TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        ToolTip = "当前单元格内容，可选中复制"
    };
    private readonly Button previous = new() { Content = "前一组列" };
    private readonly Button next = new() { Content = "后一组列" };
    private readonly TextBlock range = new() { Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel pager = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0) };
    private readonly Style textStyle = new(typeof(TextBlock));
    private const int StatisticsLimit = 4096;
    private readonly TextBlock statistics = new()
    {
        Margin = new Thickness(10, 0, 10, 6),
        TextWrapping = TextWrapping.Wrap,
        ToolTip = "拖动或按 Shift 连选，按 Ctrl 追加。仅统计普通十进制数（小数点为 .，最多 28 位数字），忽略行号、空白、百分比和其他文本。"
    };
    private int firstColumn = 1;
    private int width;

    public TablePreviewGrid()
    {
        view = new ListCollectionView(rows);
        AddViewTools();
        var bar = new DockPanel { Margin = new Thickness(10, 6, 10, 6) };
        pager.Children.Add(previous);
        pager.Children.Add(range);
        pager.Children.Add(next);
        SetDock(pager, Dock.Right);
        bar.Children.Add(pager);
        bar.Children.Add(address);
        bar.Children.Add(value);
        SetDock(bar, Dock.Bottom);
        statistics.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        SetDock(statistics, Dock.Bottom);
        Children.Add(statistics);
        Children.Add(bar);
        Children.Add(grid);
        previous.Click += (_, _) => ChangeGroup(firstColumn - GroupSize);
        next.Click += (_, _) => ChangeGroup(firstColumn + GroupSize);

        grid.SetResourceReference(DataGrid.RowBackgroundProperty, "SurfaceBrush");
        grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "SurfaceAltBrush");
        grid.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty, "BorderBrush");
        grid.SetResourceReference(DataGrid.VerticalGridLinesBrushProperty, "BorderBrush");
        grid.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        grid.ColumnHeaderStyle = new Style(typeof(DataGridColumnHeader))
        {
            Setters =
            {
                new Setter(Control.BackgroundProperty, new DynamicResourceExtension("SurfaceAltBrush")),
                new Setter(Control.ForegroundProperty, new DynamicResourceExtension("TextSecondaryBrush")),
                new Setter(Control.PaddingProperty, new Thickness(10, 7, 10, 7)),
                new Setter(Control.FontWeightProperty, FontWeights.SemiBold)
            }
        };
        textStyle.Setters.Add(new Setter(MarginProperty, new Thickness(9, 6, 9, 6)));
        textStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        CellFontSize = 14;
        grid.ItemsSource = view;
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "#",
            Binding = new Binding(nameof(GridRow.Number)),
            Width = 88,
            ElementStyle = textStyle
        });
        grid.FrozenColumnCount = 1;
        grid.CurrentCellChanged += (_, _) => UpdateValue();
        grid.SelectedCellsChanged += (_, _) => UpdateStatistics();
        Clear();
    }

    public double CellFontSize
    {
        set
        {
            grid.FontSize = value;
            grid.RowHeight = Math.Ceiling(value * 1.6) + 12;
        }
    }

    internal event Action? LoadRequested;
    internal event Action? ExportRequested;
    internal bool FullTable { get; private set; }

    internal ImmutableArray<string>[] Snapshot() => PrintableRows().Select(row => row.Cells).ToArray();

    internal void ReplaceAll(IReadOnlyList<TabularPage> pages)
    {
        var loaded = new ObservableCollection<GridRow>();
        var columns = 0;
        foreach (var page in pages)
            for (var i = 0; i < page.Rows.Length; i++)
            {
                loaded.Add(new GridRow(page.RowNumber(i), page.Rows[i]));
                columns = Math.Max(columns, page.Rows[i].Length);
            }

        var selected = target.SelectedIndex;
        rows = loaded;
        view = new ListCollectionView(rows);
        grid.ItemsSource = view;
        width = columns;
        FullTable = true;
        if (sortColumn > width) sortColumn = 0;
        if (filterColumn > width) filterColumn = 0;
        ChangeGroup(firstColumn <= width ? firstColumn : 1);
        if (selected >= 0 && selected < target.Items.Count) target.SelectedIndex = selected;
        ApplyView();
    }

    public int RowCount => rows.Count;
    internal string StatisticsText => statistics.Text;
    public string SelectedAddress => address.Text;
    public string SelectedValue => value.Text;
    public int VisibleColumnCount => grid.Columns.Count - 1;
    public string PrintText(int limit)
    {
        // The caller reports an oversized view. Stop once it can make that decision.
        var text = new System.Text.StringBuilder();
        var first = true;
        foreach (var row in PrintableRows())
        {
            if (!first) text.AppendLine();
            first = false;
            for (var i = 0; i < row.Cells.Length; i++)
            {
                if (i > 0) text.Append("  │  ");
                text.Append(row.Cells[i]);
                if (text.Length > limit) return text.ToString();
            }
            if (text.Length > limit) break;
        }
        return text.ToString();
    }

    public void Clear()
    {
        FullTable = false;
        autoWidth.IsChecked = false;
        rows.Clear();
        ResetView();
        width = 0;
        ChangeGroup(1);
    }

    public void Append(TabularPage page)
    {
        for (var i = 0; i < page.Rows.Length; i++)
        {
            rows.Add(new GridRow(page.RowNumber(i), page.Rows[i]));
            width = Math.Max(width, page.Rows[i].Length);
        }
        ExtendColumns();
    }

    public bool SelectCell(TableCellAddress cell)
    {
        var row = rows.FirstOrDefault(item => item.Number == cell.Row);
        if (row is null || cell.Column < 1 || cell.Column > width) return false;
        if (ReferenceEquals(row, pinned) || !Matches(row))
        {
            if (ReferenceEquals(row, pinned)) freeze.IsChecked = false;
            if (!Matches(row)) ClearFilter();
            else ApplyView();
        }
        var group = (cell.Column - 1) / GroupSize * GroupSize + 1;
        if (firstColumn != group) ChangeGroup(group);
        var column = grid.Columns[cell.Column - firstColumn + 1];
        var info = new DataGridCellInfo(row, column);
        grid.SelectedCells.Clear();
        grid.CurrentCell = info;
        if (!grid.SelectedCells.Contains(info)) grid.SelectedCells.Add(info);
        if (grid.IsLoaded) grid.ScrollIntoView(row, column);
        UpdateValue();
        return true;
    }

    private void ChangeGroup(int start)
    {
        grid.SelectedCells.Clear();
        if (grid.CurrentCell.IsValid) grid.CurrentCell = default;
        while (grid.Columns.Count > 1) grid.Columns.RemoveAt(grid.Columns.Count - 1);
        target.Items.Clear();
        firstColumn = start;
        UpdateStatistics();
        ExtendColumns();
        address.Text = "单元格";
        value.Clear();
        if (grid.IsLoaded && view.Count > 0 && grid.Columns.Count > 1)
            grid.ScrollIntoView(null, grid.Columns[1]);
    }

    private void ExtendColumns()
    {
        var end = Math.Min(width, firstColumn + GroupSize - 1);
        for (var column = firstColumn + VisibleColumnCount; column <= end; column++)
        {
            target.Items.Add(TableCellAddress.ColumnName(column));
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = TableCellAddress.ColumnName(column),
                Binding = new Binding($"[{column - 1}]") { Mode = BindingMode.OneWay },
                ElementStyle = textStyle,
                MinWidth = 60,
                MaxWidth = 460,
                Width = autoWidth.IsChecked == true ? DataGridLength.Auto : new DataGridLength(146)
            });
        }
        if (target.SelectedIndex < 0 && target.Items.Count > 0) target.SelectedIndex = 0;
        RefreshHeaders();
        pager.Visibility = width > GroupSize ? Visibility.Visible : Visibility.Collapsed;
        previous.IsEnabled = firstColumn > 1;
        next.IsEnabled = end < width;
        range.Text = end == 0 ? "" : $"{TableCellAddress.ColumnName(firstColumn)} – {TableCellAddress.ColumnName(end)}";
    }

    private IEnumerable<string> SelectedValues()
    {
        foreach (var cell in grid.SelectedCells)
        {
            // Column zero is frozen row numbering. No visual containers are needed.
            if (cell.Item is not GridRow row || cell.Column is not { } column) continue;
            var index = grid.Columns.IndexOf(column);
            if (index > 0) yield return row[firstColumn + index - 2];
        }
    }

    private void UpdateStatistics()
    {
        if (grid.SelectedCells.Count > StatisticsLimit)
        {
            statistics.Text = $"选区超过 {StatisticsLimit} 格（含行号），请缩小选区后统计";
            return;
        }

        var stats = TableSelectionStatistics.Calculate(SelectedValues());
        if (stats.Count == 0)
        {
            statistics.Text = "拖动选择单元格查看统计 · Ctrl 追加选择";
            return;
        }

        var label = $"已选 {stats.Count} 格   数值 {stats.NumericCount}";
        if (stats.NumericCount == 0)
        {
            statistics.Text = label;
            return;
        }

        var totals = stats.Sum is null
            ? "合计与平均值超出范围"
            : $"合计 {stats.Sum:G29}   平均 {stats.Average:G12}";
        statistics.Text = $"{label}   {totals}   最小 {stats.Minimum:G29}   最大 {stats.Maximum:G29}";
    }

    private void UpdateValue()
    {
        var index = grid.CurrentCell.Column is { } column ? grid.Columns.IndexOf(column) : -1;
        if (grid.CurrentCell.Item is not GridRow row || index <= 0)
        {
            address.Text = "单元格";
            value.Clear();
            return;
        }
        var number = firstColumn + index - 1;
        address.Text = new TableCellAddress(row.Number, number).ToString();
        value.Text = row[number - 1];
        value.ScrollToHome();
    }

    private sealed record GridRow(long Number, ImmutableArray<string> Cells)
    {
        public string this[int index] => (uint)index < (uint)Cells.Length ? Cells[index] : string.Empty;
    }
}
