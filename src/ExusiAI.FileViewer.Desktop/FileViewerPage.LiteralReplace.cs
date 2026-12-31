using System.Windows;
using System.Windows.Controls;
using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Desktop;

internal sealed partial class FileViewerPage
{
    internal void ReplaceText()
    {
        bool Editable() => !disposed && document is IEditableTextDocument && textPreviewFullyLoaded &&
            !textPreview.IsReadOnly && !markdownPreviewMode && !pagePreviewMode && !loadingTextPreview;
        if (!Editable())
        {
            status.Text = "请先完整加载文本并启用编辑。";
            return;
        }
        var original = document;
        var snapshot = textPreview.Text;
        var start = textPreview.SelectionStart;
        var length = textPreview.SelectionLength;
        var root = new DockPanel { Margin = new Thickness(16) };
        var dialog = new Window
        {
            Owner = Window.GetWindow(this), Title = "查找替换 · 纯文本", Content = root,
            Width = 590, Height = 490, MinWidth = 440, MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var top = new StackPanel();
        var find = new TextBox { MaxLength = 512 };
        var replacement = new TextBox { MaxLength = 4096 };
        var scope = new CheckBox { Content = "仅选区", IsEnabled = length > 0, IsChecked = length > 0 };
        var exact = new CheckBox { Content = "区分大小写", Margin = new Thickness(20, 0, 0, 0) };
        var switches = new WrapPanel { Margin = new Thickness(0, 10, 0, 10) };
        switches.Children.Add(scope);
        switches.Children.Add(exact);
        top.Children.Add(new TextBlock { Text = "查找内容" });
        top.Children.Add(find);
        top.Children.Add(new TextBlock { Text = "替换为（留空即删除）", Margin = new Thickness(0, 8, 0, 0) });
        top.Children.Add(replacement);
        top.Children.Add(switches);
        var info = new TextBlock { Margin = new Thickness(0, 0, 0, 6) };
        top.Children.Add(info);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var one = CreateSecondaryButton("替换所选项");
        var all = CreateSecondaryButton("全部替换");
        var cancel = CreateSecondaryButton("取消");
        cancel.IsCancel = true;
        AddCommand(buttons, one);
        AddCommand(buttons, all);
        AddCommand(buttons, cancel);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        var list = new ListBox();
        root.Children.Add(list);
        var previous = CreateSecondaryButton("上一批");
        var next = CreateSecondaryButton("下一批");
        AddCommand(switches, previous);
        AddCommand(switches, next);
        int page = 0;
        var hits = new List<int>();
        int offset = 0;
        string source = "";
        void Preview()
        {
            offset = scope.IsChecked == true ? start : 0;
            source = scope.IsChecked == true ? snapshot.Substring(start, length) : snapshot;
            hits = LiteralReplace.Find(source, find.Text, exact.IsChecked == true);
            page = 0;
            ShowPage();
        }
        void ShowPage()
        {
            previous.IsEnabled = page > 0;
            next.IsEnabled = (page + 1) * 200 < hits.Count;
            list.ItemsSource = hits.Skip(page * 200).Take(200).Select(index =>
            {
                int left = Math.Max(0, index - 18);
                int end = Math.Min(source.Length, index + find.Text.Length + 28);
                return $"第 {offset + index + 1} 字符   " +
                    (source[left..index] + "【" + source.Substring(index, find.Text.Length) + "】" +
                     source[(index + find.Text.Length)..end]).ReplaceLineEndings(" ↵ ");
            }).ToArray();
            list.SelectedIndex = hits.Count == 0 ? -1 : 0;
            info.Text = $"匹配 {hits.Count} 项，第 {page + 1} 批。全部替换覆盖当前范围。";
            one.IsEnabled = all.IsEnabled = hits.Count > 0;
        }
        int changed = 0, replaceAt = 0, replaceLength = 0;
        string result = "";
        void Apply(bool every)
        {
            int selected = list.SelectedIndex;
            if (hits.Count == 0 || !every && selected < 0) return;
            changed = every ? hits.Count : 1;
            replaceAt = offset + (every ? 0 : hits[page * 200 + selected]);
            replaceLength = every ? source.Length : find.Text.Length;
            if (!LiteralReplace.Fits(snapshot.Length, find.Text.Length, replacement.Text.Length, changed))
            {
                info.Text = "替换结果过长，请缩小范围或精简替换内容。";
                return;
            }
            result = every ? LiteralReplace.Apply(source, hits, find.Text.Length, replacement.Text) : replacement.Text;
            dialog.DialogResult = true;
        }
        previous.Click += (_, _) => { page--; ShowPage(); };
        next.Click += (_, _) => { page++; ShowPage(); };
        find.TextChanged += (_, _) => Preview();
        exact.Click += (_, _) => Preview();
        scope.Click += (_, _) => Preview();
        one.Click += (_, _) => Apply(false);
        all.Click += (_, _) => Apply(true);
        dialog.Loaded += (_, _) => find.Focus();
        Preview();
        if (dialog.ShowDialog() != true) return;
        if (!Editable() || !ReferenceEquals(original, document) || textPreview.Text != snapshot)
        {
            status.Text = "文档已变动，未应用替换，请重新查找。";
            return;
        }
        textPreview.Focus();
        using (textPreview.DeclareChangeBlock())
        {
            textPreview.Select(replaceAt, replaceLength);
            textPreview.SelectedText = result;
        }
        textPreview.Select(replaceAt, result.Length);
        status.Text = $"已替换 {changed} 项，可按 Ctrl+Z 撤销。";
    }
}
