using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Desktop;

internal sealed partial class WorkbookEditorWindow
{
    private ObservableCollection<Line> lines = new();
    private int first;
    private long top;
    private MergeLayer? overlay;
    private (TableCellAddress Start, TableCellAddress End)? drag;

    private double ColumnPixels(int column) => Math.Clamp(book.Dimension(current, true, column) * 7 + 4, 20, 1800);

    private void AddColumn(int i, bool prepend = false)
    {
        var style = new Style(typeof(TextBlock));
        void Bind(DependencyProperty property, string field) =>
            style.Setters.Add(new Setter(property, new Binding($"[{i}].{field}") { Mode = BindingMode.OneWay }));
        Bind(TextBlock.FontFamilyProperty, "Face");
        Bind(TextBlock.TextAlignmentProperty, "Alignment");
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
        var cell = new Style(typeof(DataGridCell));
        cell.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        cell.Setters.Add(new Setter(Control.BorderBrushProperty, new Binding($"[{i}].Edge") { Mode = BindingMode.OneWay }));
        var column = new DataGridTextColumn { CellStyle = cell, Header = TableCellAddress.ColumnName(i),
            Width = ColumnPixels(i), ElementStyle = style,
            Binding = new Binding($"[{i}].Text") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit } };
        if (prepend) grid.Columns.Insert(1, column);
        else grid.Columns.Add(column);
    }

    private void AppendColumns(int count)
    {
        while (count-- > 0 && first + grid.Columns.Count - 1 <= 16384)
            AddColumn(first + grid.Columns.Count - 1);
    }

    private void AppendRows(int count)
    {
        while (count-- > 0 && top + lines.Count <= 1048576)
            lines.Add(new Line(book, current, top + lines.Count, () => first, RenderValue));
    }

    private void EnsureViewport()
    {
        if (current == "" || first < 1) return;
        var width = grid.Columns.Sum(c => c.Width.Value);
        while (width <= grid.ActualWidth && first + grid.Columns.Count - 1 <= 16384)
        {
            int next = first + grid.Columns.Count - 1;
            AddColumn(next);
            width += ColumnPixels(next);
        }
    }

    private void Extend(object sender, ScrollChangedEventArgs e)
    {
        overlay?.InvalidateVisual();
        if (saving || current == "" || e.OriginalSource is not ScrollViewer viewer || e.ViewportHeight <= 0) return;
        if (viewer.ScrollableHeight == 0 || (e.VerticalChange > 0 && viewer.ScrollableHeight - e.VerticalOffset < 12)) AppendRows(HeightBlock);
        if (e.ViewportWidth > 0 && viewer.ScrollableWidth == 0) EnsureViewport();
        else if (e.HorizontalChange > 0 && viewer.ScrollableWidth - e.HorizontalOffset < 250) AppendColumns(WidthBlock);
        if (e.VerticalChange < 0 && e.VerticalOffset < 10 && top > 1)
        {
            var n = (int)Math.Min(HeightBlock, top - 1);
            for (int j = 0; j < n; j++) lines.Insert(0, new Line(book, current, --top, () => first, RenderValue));
            viewer.ScrollToVerticalOffset(e.VerticalOffset + n);
        }
        if (e.HorizontalChange < 0 && e.HorizontalOffset < 150 && first > 1)
        {
            double offset = e.HorizontalOffset;
            for (int j = 0; j < WidthBlock && first > 1; j++)
            {
                offset += ColumnPixels(--first);
                AddColumn(first, true);
            }
            viewer.ScrollToHorizontalOffset(offset);
        }
    }

    private TableCellAddress[] SelectedPositions() => grid.SelectedCells
        .Where(c => c.Item is Line && grid.Columns.IndexOf(c.Column) > 0)
        .Select(c => ((Line)c.Item).At(grid.Columns.IndexOf(c.Column) - 1)).ToArray();

    private void SetSize(bool column, string text)
    {
        if (!double.TryParse(text, out var value)) { note.Text = "请输入有效尺寸"; return; }
        try
        {
            book.Resize(current, column, SelectedPositions().Select(p => column ? p.Column : (int)p.Row), value);
            ShowBlock(Position);
        }
        catch (Exception ex) { note.Text = ex.Message; }
    }

    private TableCellAddress? Hit(MouseEventArgs e)
    {
        for (var v = grid.InputHitTest(e.GetPosition(grid)) as Visual; v != null; v = VisualTreeHelper.GetParent(v) as Visual)
            if (v is DataGridCell { DataContext: Line row } cell && grid.Columns.IndexOf(cell.Column) > 0)
                return row.At(grid.Columns.IndexOf(cell.Column) - 1);
        return null;
    }

    private void WireLayout()
    {
        VirtualizingPanel.SetScrollUnit(grid, ScrollUnit.Item);
        grid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Extend));
        grid.LoadingRow += (_, e) =>
        {
            if (e.Row.Item is Line line)
                e.Row.Height = Math.Clamp(book.Dimension(current, false, (int)line.Number) * 4 / 3, 4, 546);
        };
        grid.SizeChanged += (_, _) => EnsureViewport();
        grid.Loaded += (_, _) =>
        {
            EnsureViewport();
            if (overlay == null && AdornerLayer.GetAdornerLayer(grid) is { } layer)
                layer.Add(overlay = new MergeLayer(this) { IsHitTestVisible = false });
        };
        grid.SelectedCellsChanged += (_, _) => overlay?.InvalidateVisual();
        grid.BeginningEdit += (_, _) => overlay?.InvalidateVisual();
        grid.CellEditEnding += (_, _) => overlay?.InvalidateVisual();
        grid.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Alt || Hit(e) is not { } hit || !Commit()) return;
            var cells = SelectedPositions();
            if (!cells.Contains(hit)) return;
            e.Handled = true;
            var a = new TableCellAddress(cells.Min(p => p.Row), cells.Min(p => p.Column));
            var b = new TableCellAddress(cells.Max(p => p.Row), cells.Max(p => p.Column));
            if ((b.Row - a.Row + 1) * (b.Column - a.Column + 1) != cells.Length)
            { note.Text = "请选择连续矩形区域"; return; }
            if (grid.CaptureMouse()) drag = (a, b);
        };
        grid.LostMouseCapture += (_, _) => drag = null;
        grid.PreviewMouseMove += (_, e) =>
        {
            if (drag is { } source && Hit(e) is { } to) note.Text = $"填充 {source.Start}:{source.End} → {to}";
        };
        grid.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (drag is not { } source) return;
            e.Handled = true;
            var target = Hit(e);
            grid.ReleaseMouseCapture();
            if (target is not { } to) { Status(); return; }
            try
            {
                book.Fill(current, source.Start, source.End, to);
                ShowBlock(to);
            }
            catch (Exception ex) { note.Text = ex.Message; }
        };
    }

    private sealed class MergeLayer(WorkbookEditorWindow owner) : Adorner(owner.grid)
    {
        private static IEnumerable<DataGridCell> Cells(DependencyObject node)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is DataGridCell cell) yield return cell;
                else foreach (var nested in Cells(child)) yield return nested;
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            var grid = owner.grid;
            var sheet = owner.current;
            if (sheet == "" || !owner.book.Merges(sheet).Any()) return;
            var visible = new List<(TableCellAddress At, Rect Bounds, bool Editing, bool Selected)>();
            double header = 0;
            foreach (var cell in Cells(grid))
            {
                if (!cell.IsVisible || cell.DataContext is not Line line) continue;
                var index = grid.Columns.IndexOf(cell.Column);
                var rect = cell.TransformToAncestor(grid).TransformBounds(new Rect(cell.RenderSize));
                if (index == 0) header = Math.Max(header, rect.Right);
                if (index > 0 && rect.IntersectsWith(new Rect(grid.RenderSize)))
                    visible.Add((line.At(index - 1), rect, cell.IsEditing, cell.IsSelected));
            }
            if (visible.Count == 0) return;
            var clip = new Rect(grid.RenderSize);
            if (grid.Template.FindName("DG_ScrollViewer", grid) is ScrollViewer viewer &&
                viewer.Template.FindName("PART_ScrollContentPresenter", viewer) is FrameworkElement body)
                clip.Intersect(body.TransformToAncestor(grid).TransformBounds(new Rect(body.RenderSize)));
            clip.Intersect(new Rect(header, 0, grid.ActualWidth, grid.ActualHeight));
            if (clip.IsEmpty) return;
            dc.PushClip(new RectangleGeometry(clip));
            foreach (var (start, end) in owner.book.Merges(sheet))
            {
                var area = Rect.Empty;
                bool editing = false, selected = false;
                foreach (var c in visible)
                {
                    if (c.At.Row < start.Row || c.At.Row > end.Row || c.At.Column < start.Column || c.At.Column > end.Column) continue;
                    area.Union(c.Bounds);
                    editing |= c.Editing;
                    selected |= c.Selected;
                }
                if (editing || area.IsEmpty || area.Width < 2) continue;
                var style = owner.book.Look(sheet, start.ToString());
                var slot = new Slot(owner.book.Get(sheet, start.ToString()), style);
                dc.DrawRectangle(selected ? SystemColors.HighlightBrush : slot.Fill,
                    new Pen(style.Border == true ? Brushes.Black : Brushes.LightGray, 1), area);
                var text = new FormattedText(owner.RenderValue(sheet, start.ToString()), System.Globalization.CultureInfo.CurrentCulture,
                    System.Windows.FlowDirection.LeftToRight, new Typeface(slot.Face, FontStyles.Normal, slot.Weight, FontStretches.Normal),
                    slot.Points, selected ? SystemColors.HighlightTextBrush : slot.Ink, VisualTreeHelper.GetDpi(grid).PixelsPerDip)
                    { MaxTextWidth = Math.Max(1, area.Width - 10), TextAlignment = slot.Alignment };
                dc.PushClip(new RectangleGeometry(area));
                dc.DrawText(text, new Point(area.Left + 5, area.Top + 3));
                dc.Pop();
            }
            dc.Pop();
        }
    }
}
