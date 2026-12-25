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
internal sealed class TablePreviewGrid : DockPanel
{
    private const int GroupSize = 64;
    private readonly ObservableCollection<GridRow> rows = [];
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
        SelectionMode = DataGridSelectionMode.Single,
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
    private int firstColumn = 1;
    private int width;

    public TablePreviewGrid()
    {
        var bar = new DockPanel { Margin = new Thickness(10, 6, 10, 6) };
        pager.Children.Add(previous);
        pager.Children.Add(range);
        pager.Children.Add(next);
        SetDock(pager, Dock.Right);
        bar.Children.Add(pager);
        bar.Children.Add(address);
        bar.Children.Add(value);
        SetDock(bar, Dock.Bottom);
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
        grid.ItemsSource = rows;
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "#",
            Binding = new Binding(nameof(GridRow.Number)),
            Width = 88,
            ElementStyle = textStyle
        });
        grid.FrozenColumnCount = 1;
        grid.CurrentCellChanged += (_, _) => UpdateValue();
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

    public int RowCount => rows.Count;
    public string SelectedAddress => address.Text;
    public string SelectedValue => value.Text;
    public int VisibleColumnCount => grid.Columns.Count - 1;
    public string PrintText(int limit)
    {
        // The caller reports an oversized view. Stop once it can make that decision.
        var text = new System.Text.StringBuilder();
        foreach (var row in rows)
        {
            if (!ReferenceEquals(row, rows[0])) text.AppendLine();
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
        rows.Clear();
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
        firstColumn = start;
        ExtendColumns();
        address.Text = "单元格";
        value.Clear();
        if (grid.IsLoaded && rows.Count > 0 && grid.Columns.Count > 1)
            grid.ScrollIntoView(null, grid.Columns[1]);
    }

    private void ExtendColumns()
    {
        var end = Math.Min(width, firstColumn + GroupSize - 1);
        for (var column = firstColumn + VisibleColumnCount; column <= end; column++)
        {
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = TableCellAddress.ColumnName(column),
                Binding = new Binding($"[{column - 1}]") { Mode = BindingMode.OneWay },
                ElementStyle = textStyle,
                Width = 146
            });
        }
        pager.Visibility = width > GroupSize ? Visibility.Visible : Visibility.Collapsed;
        previous.IsEnabled = firstColumn > 1;
        next.IsEnabled = end < width;
        range.Text = end == 0 ? "" : $"{TableCellAddress.ColumnName(firstColumn)} – {TableCellAddress.ColumnName(end)}";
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
