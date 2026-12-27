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
    private ListCollectionView view;
    private readonly ComboBox condition = new()
    {
        ItemsSource = new[] { "包含", "=", "≠", ">", "≥", "<", "≤", "区间" },
        SelectedIndex = 0, MinWidth = 72, ToolTip = "数值条件仅匹配普通十进制数，闭区间示例：60..90"
    };
    private readonly CheckBox autoWidth = new() { Content = "自动列宽", VerticalAlignment = VerticalAlignment.Center };
    private string applied = "包含";
    private decimal lower, upper;
    private readonly ComboBox target = new() { MinWidth = 66, ToolTip = "选择当前列组中的操作列" };
    private readonly TextBox query = new() { Width = 136, MaxLength = 256, ToolTip = "输入文字、数字或闭区间（60..90），回车应用，留空清除筛选" };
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
        Add(condition);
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
        Add(autoWidth);
        autoWidth.Click += (_, _) =>
        {
            foreach (var column in grid.Columns.Skip(1))
                column.Width = autoWidth.IsChecked == true ? DataGridLength.Auto : new DataGridLength(146);
        };
        Command("加载全表", () => LoadRequested?.Invoke());
        Command("导出结果", () => ExportRequested?.Invoke());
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
        var input = query.Text.Trim();
        var mode = condition.SelectedItem as string ?? "包含";
        if (input.Length > 0 && mode != "包含")
        {
            var parts = mode == "区间" ? input.Split("..", StringSplitOptions.None) : new[] { input };
            if (parts.Length != (mode == "区间" ? 2 : 1) ||
                !Number(parts[0], out var start) || !Number(parts[^1], out var end) || start > end)
            {
                summary.Text = "条件未应用，请输入数字或从小到大的闭区间（例如 60..90）。";
                return;
            }
            lower = start;
            upper = end;
        }
        applied = mode;
        needle = input;
        filterColumn = needle.Length == 0 ? 0 : firstColumn + target.SelectedIndex;
        ApplyView();
    }

    private void ClearFilter()
    {
        condition.SelectedIndex = 0;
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

    private static bool Number(ReadOnlySpan<char> text, out decimal number) =>
        decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out number);

    private bool Matches(GridRow row)
    {
        if (filterColumn == 0) return true;
        var value = row[filterColumn - 1];
        if (applied == "包含") return value.Contains(needle, StringComparison.OrdinalIgnoreCase);
        if (!Number(value, out var n)) return false;
        return applied switch
        {
            "=" => n == lower, "≠" => n != lower,
            ">" => n > lower, "≥" => n >= lower,
            "<" => n < lower, "≤" => n <= lower,
            "区间" => n >= lower && n <= upper,
            _ => false
        };
    }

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

        var label = $"{(FullTable ? "全表" : "已加载")} {rows.Count:N0} 行 · 显示 {view.Count:N0} 行";
        if (pinned is not null) label += "（另含冻结首行）";
        if (sortColumn > 0) label += $" · {TableCellAddress.ColumnName(sortColumn)} 列{(descending ? "降序" : "升序")}";
        if (filterColumn > 0) label += $" · {TableCellAddress.ColumnName(filterColumn)} 列{applied}「{needle}」";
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
            var an = Number(a, out var av);
            var bn = Number(b, out var bv);
            var order = an != bn ? (an ? -1 : 1) :
                an ? av.CompareTo(bv) : a.CompareTo(b, StringComparison.OrdinalIgnoreCase);
            if (order == 0) return left.Number.CompareTo(right.Number);
            return reverse ? -Math.Sign(order) : order;
        }
    }
}
