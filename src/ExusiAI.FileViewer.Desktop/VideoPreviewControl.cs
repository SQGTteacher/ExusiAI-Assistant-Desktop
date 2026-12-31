using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using LibVLCSharp.WPF;

namespace ExusiAI.FileViewer.Desktop;

/// <summary>Owns decoder lifetime; VLC callbacks never directly modify WPF controls.</summary>
internal sealed class VideoPreviewControl : Grid, IDisposable
{
    public event EventHandler? BackRequested;
    private readonly Button back = new() { Content = "返回幻灯片", Visibility = Visibility.Collapsed, Margin = new Thickness(4) };
    private readonly VideoView view = new();
    private readonly Button play = new() { Content = "播放", MinWidth = 68, Margin = new Thickness(4) };
    private readonly Slider seek = new() { Minimum = 0, Maximum = 1, MinWidth = 120, Margin = new Thickness(12, 0, 12, 0), IsEnabled = false };
    private readonly Slider volume = new() { Minimum = 0, Maximum = 100, Value = 80, Width = 90, Margin = new Thickness(8, 0, 8, 0) };
    private readonly TextBlock message = new() { Text = "点击播放开始本地解码", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8) };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private LibVLC? vlc;
    private MediaPlayer? player;
    private bool dragging;
    private bool updating;
    private readonly ComboBox chapters = new() { Width = 132, Margin = new Thickness(4), ToolTip = "本次视频的时间标记" };
    private readonly List<long> chapterTimes = new();
    private readonly Button markChapter = new() { Content = "添加标记", IsEnabled = false, Margin = new Thickness(4) };
    private readonly Button goChapter = new() { Content = "跳转", IsEnabled = false, Margin = new Thickness(4), ToolTip = "跳转并退出 A/B 循环" };
    private int generation;
    private static readonly float[] Rates = [.5f, .75f, 1f, 1.25f, 1.5f, 2f];
    private readonly ComboBox speed = new()
    {
        ItemsSource = new[] { "0.5×", "0.75×", "1×", "1.25×", "1.5×", "2×" },
        SelectedIndex = 2, Margin = new Thickness(4), ToolTip = "播放速度", IsEnabled = false
    };
    private readonly Button rewind = new() { Content = "−10 秒", Margin = new Thickness(4), IsEnabled = false };
    private readonly Button forward = new() { Content = "+10 秒", Margin = new Thickness(4), IsEnabled = false };
    private readonly ExusiAI.FileViewer.Core.PlaybackRange range = new();
    private readonly TextBlock marks = new() { VerticalAlignment = VerticalAlignment.Center };

    public VideoPreviewControl()
    {
        RowDefinitions.Add(new RowDefinition());
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Children.Add(view);
        var controls = new DockPanel { Margin = new Thickness(12, 8, 12, 8) };
        controls.Children.Add(back);
        back.Click += (_, _) => BackRequested?.Invoke(this, EventArgs.Empty);
        controls.Children.Add(play);
        var stop = new Button { Content = "停止", MinWidth = 60, Margin = new Thickness(4) };
        controls.Children.Add(stop);
        DockPanel.SetDock(volume, Dock.Right);
        controls.Children.Add(volume);
        controls.Children.Add(seek);
        SetRow(controls, 1); Children.Add(controls);
        var footer = new WrapPanel();
        footer.Children.Add(message);
        var start = new Button { Content = "设 A", Margin = new Thickness(4) };
        var end = new Button { Content = "设 B 并循环", Margin = new Thickness(4) };
        var reset = new Button { Content = "取消循环", Margin = new Thickness(4) };
        footer.Children.Add(rewind);
        footer.Children.Add(forward);
        footer.Children.Add(speed);
        rewind.Click += (_, _) => Jump(false);
        forward.Click += (_, _) => Jump(true);
        speed.SelectionChanged += (_, _) =>
        {
            if (updating || player is null || !speed.IsEnabled || speed.SelectedIndex < 0) return;
            var rate = Rates[speed.SelectedIndex];
            if (player.SetRate(rate) != 0)
            {
                speed.IsEnabled = false;
                speed.SelectedIndex = Array.IndexOf(Rates, player.Rate);
                marks.Text = "当前媒体不支持该速度";
            }
        };
        footer.Children.Add(start);
        footer.Children.Add(end);
        footer.Children.Add(reset);
        footer.Children.Add(marks);
        footer.Children.Add(markChapter);
        footer.Children.Add(chapters);
        footer.Children.Add(goChapter);
        var remove = new Button { Content = "删除标记", Margin = new Thickness(4), IsEnabled = false };
        footer.Children.Add(remove);
        chapters.SelectionChanged += (_, _) => remove.IsEnabled = chapters.SelectedIndex >= 0;
        markChapter.Click += (_, _) =>
        {
            if (player?.IsSeekable != true || dragging) return;
            var time = player.Time;
            var index = ExusiAI.FileViewer.Core.VideoChapters.Insert(chapterTimes, time, player.Length);
            if (index < 0) { marks.Text = "请选择有效位置，每个视频最多 50 个标记"; return; }
            RefreshChapters(index);
        };
        goChapter.Click += (_, _) =>
        {
            var index = chapters.SelectedIndex;
            if (player?.IsSeekable != true || dragging || index < 0 || index >= chapterTimes.Count) return;
            ClearRange();
            player.Time = chapterTimes[index];
        };
        remove.Click += (_, _) =>
        {
            var index = chapters.SelectedIndex;
            if (index < 0 || index >= chapterTimes.Count) return;
            chapterTimes.RemoveAt(index);
            RefreshChapters(Math.Min(index, chapterTimes.Count - 1));
        };
        SetRow(footer, 2);
        Children.Add(footer);
        start.Click += (_, _) =>
        {
            if (player?.IsSeekable != true || player.Time < 0) { marks.Text = "请先播放可定位的视频"; return; }
            range.Begin(player.Time);
            marks.Text = $"A {TimeSpan.FromMilliseconds(range.Start!.Value):g}";
        };
        end.Click += (_, _) =>
        {
            if (player?.IsSeekable != true || !range.Finish(player.Time, player.Length))
            {
                marks.Text = "请先设 A，B 至少晚 1 秒，距片尾至少 1 秒";
                return;
            }
            player.Time = range.Start!.Value;
            marks.Text = $"循环 {TimeSpan.FromMilliseconds(range.Start!.Value):g} – {TimeSpan.FromMilliseconds(range.End!.Value):g}";
        };
        reset.Click += (_, _) => ClearRange();
        play.Click += (_, _) =>
        {
            if (player is null) return;
            if (player.IsPlaying) player.Pause();
            else if (!player.Play()) message.Text = "无法播放：视频损坏或解码器不支持此文件。";
            else timer.Start();
        };
        stop.Click += (_, _) => { ClearRange(); player?.Stop(); seek.Value = 0; play.Content = "播放"; };
        volume.ValueChanged += (_, _) => { if (player is not null) player.Volume = (int)volume.Value; };
        seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => dragging = true));
        seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            dragging = false;
            if (player?.IsSeekable == true) player.Time = (long)seek.Value;
        }));
        seek.ValueChanged += (_, _) =>
        {
            if (!dragging && !updating && player?.IsSeekable == true) player.Time = (long)seek.Value;
        };
        timer.Tick += (_, _) =>
        {
            if (player is null) return;
            updating = true;
            if (!dragging && player.IsPlaying && player.IsSeekable && range.SeekTarget(player.Time) is long target)
                player.Time = target;
            seek.Maximum = Math.Max(1, player.Length);
            seek.IsEnabled = player.IsSeekable;
            speed.IsEnabled = player.IsPlaying || player.State == VLCState.Paused;
            if (speed.IsEnabled && !speed.IsDropDownOpen) speed.SelectedIndex = Array.IndexOf(Rates, player.Rate);
            rewind.IsEnabled = forward.IsEnabled = speed.IsEnabled && player.IsSeekable && player.Length > 0;
            markChapter.IsEnabled = rewind.IsEnabled;
            goChapter.IsEnabled = rewind.IsEnabled && chapters.SelectedIndex >= 0;
            if (!dragging) seek.Value = Math.Clamp(player.Time, 0, seek.Maximum);
            play.Content = player.IsPlaying ? "暂停" : "播放";
            if (player.Length > 0)
                message.Text = $"{TimeSpan.FromMilliseconds(Math.Max(0, player.Time)):hh\\:mm\\:ss} / {TimeSpan.FromMilliseconds(player.Length):hh\\:mm\\:ss} · LibVLC 本地解码";
            updating = false;
        };
    }

    public void Open(string filePath, bool embedded = false)
    {
        Close();
        back.Visibility = embedded ? Visibility.Visible : Visibility.Collapsed;
        var currentGeneration = generation;
        try
        {
            LibVLCSharp.Shared.Core.Initialize();
            vlc = new LibVLC("--no-video-title-show", "--no-metadata-network-access");
            player = new MediaPlayer(vlc) { Volume = (int)volume.Value };
            player.EncounteredError += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (currentGeneration != generation) return;
                timer.Stop();
                message.Text = "视频解码失败：请检查文件是否损坏、加密或使用不支持的编码。";
                play.Content = "重试";
            }));
            using var media = new Media(vlc, Path.GetFullPath(filePath), FromType.FromPath);
            player.Media = media;
            view.MediaPlayer = player;
            message.Text = "点击播放开始本地解码";
            timer.Start();
        }
        catch (Exception exception) when (exception is VLCException or DllNotFoundException or BadImageFormatException)
        {
            Close();
            message.Text = "无法初始化视频解码库：" + exception.Message;
        }
    }

    private void RefreshChapters(int index)
    {
        chapters.ItemsSource = chapterTimes.Select(t => TimeSpan.FromMilliseconds(t).ToString("g")).ToArray();
        chapters.SelectedIndex = index;
        goChapter.IsEnabled = rewind.IsEnabled && index >= 0;
    }

    private void Jump(bool ahead)
    {
        if (player?.IsSeekable != true || dragging || player.Length <= 0) return;
        player.Time = ExusiAI.FileViewer.Core.VideoJump.Target(player.Time, player.Length, ahead, range.Start, range.End);
    }

    private void ClearRange()
    {
        range.Reset();
        marks.Text = "";
    }

    public void Close()
    {
        ClearRange();
        dragging = false;
        speed.IsEnabled = rewind.IsEnabled = forward.IsEnabled = false;
        speed.SelectedIndex = 2;
        chapterTimes.Clear();
        RefreshChapters(-1);
        markChapter.IsEnabled = false;
        generation++;
        timer.Stop();
        view.MediaPlayer = null;
        player?.Stop();
        player?.Dispose(); player = null;
        vlc?.Dispose(); vlc = null;
        updating = true;
        seek.Value = 0; seek.IsEnabled = false;
        updating = false;
        play.Content = "播放";
    }
    public void Dispose() => Close();
}
