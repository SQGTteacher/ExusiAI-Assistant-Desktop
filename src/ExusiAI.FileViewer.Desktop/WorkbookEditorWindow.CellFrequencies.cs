using System.Windows;
using System.Windows.Controls;
using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Desktop;

internal sealed partial class WorkbookEditorWindow
{
    private void AnalyzeSelection()
    {
        if (grid.SelectedCells.Count is < 1 or > 5000)
        {
            note.Text = "请选中 1 至 5000 个数据单元格。";
            return;
        }
        try
        {
            var cells = grid.SelectedCells.ToArray();
            var values = new List<string>(cells.Length);
            foreach (var cell in cells)
            {
                var index = grid.Columns.IndexOf(cell.Column);
                if (index < 1 || cell.Item is not Line line)
                    throw new InvalidOperationException("请排除行号列。");
                values.Add(RenderValue(current, line.At(index - 1).ToString()));
            }
            var groups = CellFrequencies.Count(values);
            var blank = groups.FirstOrDefault(x => x.Blank)?.Count ?? 0;
            var panel = new DockPanel { Margin = new Thickness(16) };
            var dialog = new Window
            {
                Owner = this, Title = "选区分析 · " + current, Content = panel,
                Width = 560, Height = 480, MinWidth = 410, MinHeight = 320,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var header = new StackPanel();
            header.Children.Add(new TextBlock
            {
                Text = $"共 {cells.Length} 格　空白 {blank} 格　非空值 {groups.Count(x => !x.Blank)} 种",
                FontSize = 16, Margin = new Thickness(0, 0, 0, 10)
            });
            var query = new TextBox { MaxLength = 256, ToolTip = "按显示值筛选，不区分大小写" };
            header.Children.Add(new TextBlock { Text = "筛选显示值（分组区分大小写，空白合并统计）" });
            header.Children.Add(query);
            var repeated = new CheckBox { Content = "只看重复项", Margin = new Thickness(0, 8, 0, 8) };
            header.Children.Add(repeated);
            DockPanel.SetDock(header, Dock.Top);
            panel.Children.Add(header);
            var bottom = new StackPanel();
            var info = new TextBlock { Margin = new Thickness(0, 8, 0, 8), TextWrapping = TextWrapping.Wrap };
            bottom.Children.Add(info);
            var actions = new WrapPanel();
            var locate = new Button { Content = "选中原单元格", Padding = new Thickness(8, 4, 8, 4), IsDefault = true };
            var copy = new Button { Content = "复制筛选统计", Padding = locate.Padding, Margin = new Thickness(8, 0, 8, 0) };
            actions.Children.Add(locate);
            actions.Children.Add(copy);
            actions.Children.Add(new Button { Content = "关闭", IsCancel = true, Padding = locate.Padding });
            bottom.Children.Add(actions);
            DockPanel.SetDock(bottom, Dock.Bottom);
            panel.Children.Add(bottom);
            var list = new ListBox { DisplayMemberPath = nameof(CellFrequencies.Group.Label) };
            panel.Children.Add(list);
            CellFrequencies.Group[] shown = [];
            void Refresh()
            {
                shown = CellFrequencies.Filter(groups, query.Text, repeated.IsChecked == true);
                list.ItemsSource = shown;
                list.SelectedIndex = shown.Length == 0 ? -1 : 0;
                locate.IsEnabled = copy.IsEnabled = shown.Length > 0;
                info.Text = $"匹配 {shown.Length} 组，共 {shown.Sum(x => x.Count)} 格。双击定位。";
            }
            query.TextChanged += (_, _) => Refresh();
            repeated.Click += (_, _) => Refresh();
            locate.Click += (_, _) => { if (list.SelectedItem is not null) dialog.DialogResult = true; };
            list.MouseDoubleClick += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject source &&
                    ItemsControl.ContainerFromElement(list, source) is ListBoxItem && list.SelectedItem is not null)
                    dialog.DialogResult = true;
            };
            copy.Click += (_, _) =>
            {
                try { Clipboard.SetText(CellFrequencies.Report(shown)); info.Text = $"已复制 {shown.Length} 组统计。"; }
                catch (System.Runtime.InteropServices.ExternalException) { info.Text = "剪贴板忙，请重试。"; }
            };
            Refresh();
            if (dialog.ShowDialog() != true || list.SelectedItem is not CellFrequencies.Group selected) return;
            var matches = cells.Where((_, i) => selected.Matches(values[i])).ToArray();
            grid.CurrentCell = matches[0];
            grid.SelectedCells.Clear();
            foreach (var cell in matches) grid.SelectedCells.Add(cell);
            grid.ScrollIntoView(matches[0].Item, matches[0].Column);
            note.Text = $"已定位 {matches.Length} 格。";
        }
        catch (Exception ex) { note.Text = ex.Message; }
    }
}
