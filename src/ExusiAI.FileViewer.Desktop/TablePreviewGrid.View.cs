using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Desktop;

internal sealed partial class TablePreviewGrid
{
    private readonly ListCollectionView view;
    private readonly ComboBox target = new() { MinWidth = 66, ToolTip = "选择当前列组中的操作列" };
    private readonly TextBox query = new() { Width = 136, MaxLength = 256, ToolTip = "包含文字，不区分大小写。回车应用，留空清除筛选" };
    private readonly CheckBox freeze = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock summary = new() { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 10, 4) };
    private GridRow? pinned;
    private int sortColumn;
    private bool descending;
    private int filterColumn;
    private string needle = "";

    private void AddViewTools()
    {
        var tools = new WrapPanel { Margin = new Thickness(6, 4, 6, 0) };
        void Add(Control control)
        {
            control.Margin = new Thickness(4, 2, 4, 4);
            tools.Children.Add(control);
        }
        void Command(string title, Action execute)
        {
            var button = new Button { Content = title, Padding = new Thickness(8, 3, 8, 3) };
            button.Click += (_, _) => execute();
            Add(button);
        }

        Add(freeze);
        freeze.Click += (_, _) => ApplyView();
        tools.Children.Add(new TextBlock { Text = "操作列", VerticalAlignment = VerticalAlignment.Center });
        Add(target);
        Command("升序", () => Sort(false));
        Command("降序", () => Sort(true));
        Add(query);
        query.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Filter();
        };
        Command("筛选", Filter);
        Command("清除筛选", ClearFilter);
        Command("重置视图", ResetView);
        summary.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        SetDock(tools, Dock.Top);
        SetDock(summary, Dock.Top);
        Children.Add(tools);
        Children.Add(summary);
    }

    private void Sort(bool reverse)
    {
        if (target.SelectedIndex < 0) return;
        sortColumn = firstColumn + target.SelectedIndex;
        descending = reverse;
        ApplyView();
    }

    private void Filter()
    {
        if (target.SelectedIndex < 0) return;
        needle = query.Text.Trim();
        filterColumn = needle.Length == 0 ? 0 : firstColumn + target.SelectedIndex;
        ApplyView();
    }

    private void ClearFilter()
    {
        query.Clear();
        needle = "";
        filterColumn = 0;
        ApplyView();
    }

    private void ResetView()
    {
        sortColumn = 0;
        freeze.IsChecked = false;
        ClearFilter();
    }

    private bool Matches(GridRow row) => filterColumn == 0 ||
        row[filterColumn - 1].Contains(needle, StringComparison.OrdinalIgnoreCase);

    private void ApplyView()
    {
        grid.SelectedCells.Clear();
        if (grid.CurrentCell.IsValid) grid.CurrentCell = default;
        pinned = freeze.IsChecked == true ? rows.FirstOrDefault() : null;
        using (view.DeferRefresh())
        {
            view.Filter = pinned is null && filterColumn == 0 ? null :
                item => item is GridRow row && !ReferenceEquals(row, pinned) && Matches(row);
            view.CustomSort = sortColumn == 0 ? null : new RowOrder(sortColumn - 1, descending);
        }
        RefreshHeaders();
        UpdateValue();
        UpdateStatistics();
        if (grid.IsLoaded && view.Count > 0) grid.ScrollIntoView(view.GetItemAt(0));
    }

    private void RefreshHeaders()
    {
        freeze.IsEnabled = rows.Count > 0;
        freeze.Content = rows.Count == 0 ? "冻结首行" : $"冻结首行 ({rows[0].Number})";
        grid.Columns[0].Header = pinned is null ? "#" : $"#\n{pinned.Number}";
        for (var i = 1; i < grid.Columns.Count; i++)
        {
            var column = firstColumn + i - 1;
            var name = TableCellAddress.ColumnName(column);
            if (pinned is not null)
            {
                var cell = pinned[column - 1];
                var caption = cell.Length > 100 ? cell[..100] + "…" : cell;
                name += "\n" + caption.ReplaceLineEndings(" ");
            }
            grid.Columns[i].Header = name;
        }

        var label = $"已加载 {rows.Count:N0} 行 · 显示 {view.Count:N0} 行";
        if (pinned is not null) label += "（另含冻结首行）";
        if (sortColumn > 0) label += $" · {TableCellAddress.ColumnName(sortColumn)} 列{(descending ? "降序" : "升序")}";
        if (filterColumn > 0) label += $" · {TableCellAddress.ColumnName(filterColumn)} 列包含「{needle}」";
        summary.Text = label;
        summary.ToolTip = label;
    }

    private IEnumerable<GridRow> PrintableRows()
    {
        if (pinned is not null) yield return pinned;
        foreach (GridRow item in view) yield return item;
    }

    // Keep a total order even for mixed columns. Blanks always come last.
    private sealed class RowOrder(int index, bool reverse) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (x is not GridRow left || y is not GridRow right) return 0;
            var a = left[index].AsSpan().Trim();
            var b = right[index].AsSpan().Trim();
            if (a.IsEmpty != b.IsEmpty) return a.IsEmpty ? 1 : -1;
            const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            var an = decimal.TryParse(a, style, CultureInfo.InvariantCulture, out var av);
            var bn = decimal.TryParse(b, style, CultureInfo.InvariantCulture, out var bv);
            var order = an != bn ? (an ? -1 : 1) :
                an ? av.CompareTo(bv) : a.CompareTo(b, StringComparison.OrdinalIgnoreCase);
            if (order == 0) return left.Number.CompareTo(right.Number);
            return reverse ? -Math.Sign(order) : order;
        }
    }
}
