using System.Windows;
using System.Windows.Controls;
using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Desktop;

internal sealed partial class FileViewerPage
{
    private readonly Button showToggle = CreateSecondaryButton("自动放映");
    private readonly Button showStop = new() { Content = "停止放映", Visibility = Visibility.Collapsed };
    private SlideSequence? sequence;
    private CancellationTokenSource? showRun;

    private SlideSequence? ConfigureShow(int pageCount)
    {
        var panel = new StackPanel { Margin = new Thickness(18) };
        var dialog = new Window
        {
            Title = "自动放映", Owner = Window.GetWindow(this), Content = panel,
            Width = 360, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        TextBox Field(string label, int value)
        {
            panel.Children.Add(new TextBlock { Text = label });
            var input = new TextBox { Text = value.ToString(), MaxLength = 9, Margin = new Thickness(0, 3, 0, 9) };
            panel.Children.Add(input);
            return input;
        }
        var first = Field("起始页", Math.Max(1, currentSlideNumber));
        var last = Field($"结束页（共 {pageCount} 页）", pageCount);
        var interval = Field("每页停留秒数（1–3600）", 10);
        var repeat = new CheckBox { Content = "循环放映" };
        panel.Children.Add(repeat);
        var hint = new TextBlock
        {
            Text = "手动切页或播放嵌入视频时停止。", TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 10)
        };
        panel.Children.Add(hint);
        var start = CreateSecondaryButton("开始放映");
        start.IsDefault = true;
        var cancel = CreateSecondaryButton("取消");
        cancel.IsCancel = true;
        var buttons = new WrapPanel();
        AddCommand(buttons, start);
        AddCommand(buttons, cancel);
        panel.Children.Add(buttons);
        SlideSequence? result = null;
        start.Click += (_, _) =>
        {
            if (int.TryParse(first.Text, out int from) && int.TryParse(last.Text, out int to) &&
                int.TryParse(interval.Text, out int seconds))
            {
                result = SlideSequence.Create(pageCount, from, to, seconds, repeat.IsChecked == true);
                if (result is not null) { dialog.DialogResult = true; return; }
            }
            hint.Text = "请填写有效页码和秒数，结束页不能早于起始页。";
        };
        return dialog.ShowDialog() == true ? result : null;
    }

    private void StopShow()
    {
        var active = showRun;
        showRun = null;
        active?.Cancel();
        sequence = null;
        showToggle.Content = "自动放映";
        showToggle.IsEnabled = true;
        showStop.Visibility = Visibility.Collapsed;
    }

    private async Task ToggleShowAsync()
    {
        if (showRun is not null)
        {
            var active = showRun;
            showRun = null;
            active.Cancel();
            showToggle.Content = "继续放映";
            return;
        }
        if (document is not ISlidePreviewDocument slides || disposed || !slideNumberBox.IsEnabled) return;
        bool starting = sequence is null;
        var plan = sequence ?? ConfigureShow(slides.SlideCount);
        if (plan is null || disposed || !ReferenceEquals(document, slides) || !IsLoaded) return;
        sequence = plan;
        using var run = new CancellationTokenSource();
        showRun = run;
        showStop.Visibility = Visibility.Visible;
        try
        {
            int page = starting ? plan.First : currentSlideNumber;
            while (!run.IsCancellationRequested && ReferenceEquals(document, slides))
            {
                if (page != currentSlideNumber)
                {
                    showToggle.IsEnabled = false;
                    if (!await NavigateSlideAsync(page, automatic: run.Token) || run.IsCancellationRequested) return;
                }
                showToggle.IsEnabled = true;
                showToggle.Content = $"暂停 · {page}/{plan.Last}";
                await Task.Delay(TimeSpan.FromSeconds(plan.Seconds), run.Token);
                if (run.IsCancellationRequested || plan.Next(page) is not int next) break;
                page = next;
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ReferenceEquals(showRun, run)) status.Text = "自动放映中断：" + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(showRun, run)) StopShow();
        }
    }
}
