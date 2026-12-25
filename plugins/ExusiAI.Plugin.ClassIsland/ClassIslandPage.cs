using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ExusiAI.Plugin.ClassIsland;

internal sealed class ClassIslandPage : UserControl
{
    private readonly ClassIslandHost host;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel controls = new();
    private readonly CheckBox settingsPart = PartOption("设置 (Settings.json)");
    private readonly CheckBox profilesPart = PartOption("课表 (Profiles)");
    private readonly CheckBox configPart = PartOption("组件等配置 (Config)");
    private readonly ComboBox backups = new() { MinWidth = 320, MaxWidth = 620,
        DisplayMemberPath = "Name", Margin = new Thickness(0, 8, 0, 10) };
    private readonly Button cancel = new() { Content = "取消当前操作", IsEnabled = false,
        HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
    private CancellationTokenSource? operation;
    private string? message;
    private bool subscribed;

    public ClassIslandPage(ClassIslandHost host)
    {
        this.host = host;
        var panel = new StackPanel { Margin = new Thickness(24), MaxWidth = 680,
            HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(new TextBlock { Text = "ClassIsland", FontSize = 26,
            FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = "原版信息岛和设置在 ExusiAI 进程内运行。",
            Margin = new Thickness(0, 8, 0, 18) });
        panel.Children.Add(status);
        panel.Children.Add(controls);
        var startup = new CheckBox { Content = "随 ExusiAI 启动显示信息岛（下次启动生效）",
            IsChecked = host.ShowOnHostStartup, Margin = new Thickness(0, 18, 0, 0) };
        startup.Click += async (_, _) => await Run(async _ =>
        {
            try { host.SetShowOnHostStartup(startup.IsChecked == true); }
            finally { startup.IsChecked = host.ShowOnHostStartup; }
            await Task.CompletedTask;
        });
        controls.Children.Add(startup);
        var followTheme = new CheckBox { Content = "跟随 ExusiAI 深浅色与强调色",
            IsChecked = host.FollowHostTheme, Margin = new Thickness(0, 18, 0, 0) };
        followTheme.Click += async (_, _) => await Run(async _ =>
        {
            try { host.SetFollowHostTheme(followTheme.IsChecked == true); }
            finally { followTheme.IsChecked = host.FollowHostTheme; }
            await Task.CompletedTask;
        });
        controls.Children.Add(followTheme);
        controls.Children.Add(new TextBlock { Text = "默认使用 ClassIsland 独立主题；关闭跟随即可恢复原版主题设置。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        var buttons = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
        Add(buttons, "显示原版信息岛", token => Command(() => host.StartWithCancellation(token), token));
        Add(buttons, "隐藏原版信息岛", token => Command(() => host.HideWithCancellation(token), token));
        Add(buttons, "打开原版设置", token => OpenPage("settings", token));
        Add(buttons, "编辑原版课表", token => OpenPage("profile", token));
        Add(buttons, "编辑信息岛组件", token => OpenPage("edit", token));
        Add(buttons, "临时换课", token => OpenPage("class-swap", token));
        controls.Children.Add(buttons);
        controls.Children.Add(new TextBlock { Text = "数据备份与恢复",
            Margin = new Thickness(0, 12, 0, 0) });
        controls.Children.Add(new TextBlock { Text = "备份时会暂时停止当前会话并关闭原版设置窗口，完成后恢复信息岛原来的显隐状态。",
            TextWrapping = TextWrapping.Wrap });
        controls.Children.Add(backups);
        var backupButtons = new WrapPanel();
        Add(backupButtons, "备份当前数据", async token =>
        {
            var backup = await host.CreateBackupAsync(token);
            message = $"已创建备份：{backup}";
            LoadBackups(backup);
        });
        Add(backupButtons, "添加外部备份", async token =>
        {
            var dialog = new OpenFolderDialog { Title = "选择要加入备份列表的 ClassIsland 备份文件夹" };
            if (dialog.ShowDialog() != true) return;
            var backup = await host.AddExternalBackupAsync(dialog.FolderName, token);
            message = $"已将外部备份加入列表，可以选择何时恢复。路径：{backup}";
            LoadBackups(backup);
        });
        Add(backupButtons, "导出所选备份", async token =>
        {
            var source = SelectedBackup();
            var dialog = new OpenFolderDialog { Title = "选择存放导出备份的文件夹" };
            if (dialog.ShowDialog() != true) return;
            var exported = await host.ExportBackupAsync(source, dialog.FolderName, token);
            message = $"已导出备份：{exported}";
        });
        Add(backupButtons, "刷新备份列表", _ => { LoadBackups(); return Task.CompletedTask; });
        Add(backupButtons, "查看备份内容", async token =>
        {
            var source = SelectedBackup();
            var preview = await host.InspectBackupAsync(source, token);
            token.ThrowIfCancellationRequested();
            MessageBox.Show(Window.GetWindow(this), $"{preview}\n\n备份目录：{source}",
                "ClassIsland 备份内容", MessageBoxButton.OK, MessageBoxImage.Information);
        });
        controls.Children.Add(backupButtons);
        controls.Children.Add(new TextBlock { Text = "导入或恢复时替换以下内容（不影响备份和导出）",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 8) });
        var options = new WrapPanel { Children = { settingsPart, profilesPart, configPart } };
        controls.Children.Add(options);
        var replaceButtons = new WrapPanel();
        Add(replaceButtons, "恢复所选备份", token => Import(SelectedBackup(), "恢复 ClassIsland 备份", token));
        Add(replaceButtons, "导入本机 ClassIsland 数据", async token =>
        {
            var dialog = new OpenFolderDialog { Title = "选择原版 ClassIsland 的 Data 文件夹" };
            var defaultPath = Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData), "ClassIsland", "Data");
            if (Directory.Exists(defaultPath)) dialog.InitialDirectory = defaultPath;
            if (dialog.ShowDialog() == true) await Import(dialog.FolderName, "导入 ClassIsland 数据", token);
        });
        controls.Children.Add(replaceButtons);
        void UpdateSelection(object sender, RoutedEventArgs args) =>
            replaceButtons.IsEnabled = SelectedParts != ImportParts.None;
        foreach (var option in options.Children.OfType<CheckBox>())
            option.Click += UpdateSelection;
        cancel.Click += (_, _) => { operation?.Cancel(); cancel.IsEnabled = false; };
        panel.Children.Add(cancel);
        Content = new ScrollViewer { Content = panel };
        Loaded += (_, _) =>
        {
            if (!subscribed) { host.StateChanged += OnStateChanged; subscribed = true; }
            try { LoadBackups(); }
            catch (Exception error) { message = error.GetBaseException().Message; }
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            host.StateChanged -= OnStateChanged;
            subscribed = false;
            operation?.Cancel();
        };
    }

    private Task OpenPage(string page, CancellationToken token) =>
        Command(() => host.OpenPageWithCancellation(page, token), token);

    private async Task Command(Func<bool> action, CancellationToken token)
    {
        if (!await Task.Run(action, token))
            throw new InvalidOperationException(host.IsBusy ? "ClassIsland 正在执行其他操作。" :
                host.LastStartupError ?? "ClassIsland 当前无法执行此操作。");
    }

    private static CheckBox PartOption(string label) =>
        new() { Content = label, IsChecked = true, Margin = new Thickness(0, 0, 18, 10) };

    private ImportParts SelectedParts =>
        (settingsPart.IsChecked == true ? ImportParts.Settings : ImportParts.None) |
        (profilesPart.IsChecked == true ? ImportParts.Profiles : ImportParts.None) |
        (configPart.IsChecked == true ? ImportParts.Config : ImportParts.None);

    private string SelectedBackup() => (backups.SelectedItem as DirectoryInfo)?.FullName
        ?? throw new InvalidOperationException("请先选择一个备份。");

    private async Task Import(string source, string title, CancellationToken token)
    {
        Task<bool> Confirm(string preview, CancellationToken promptToken) => Dispatcher.InvokeAsync(() =>
        {
            promptToken.ThrowIfCancellationRequested();
            return MessageBox.Show(Window.GetWindow(this),
                $"{preview}\n\n勾选项将整体替换，其中当前独有的文件不会保留。已有数据会先备份。"
                + "运行中的会话会暂时停止，原版设置窗口将关闭。\n\n"
                + $"来源：{source}\n\n确认替换？", title, MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }, System.Windows.Threading.DispatcherPriority.Normal, promptToken).Task;

        var parts = SelectedParts;
        var backup = await host.ImportWithPreviewAsync(source, Confirm, token, parts);
        message = File.Exists(Path.Combine(backup, "Settings.json"))
            ? $"所选数据已替换。替换前备份：{backup}"
            : $"所选数据已替换。旧数据缺少 Settings.json，无法从列表恢复。旧数据目录：{backup}";
        if (parts != ImportParts.All)
            message += "\n要完整撤销，请勾选全部三项并恢复本次替换前的备份。";
        LoadBackups(backup);
    }

    private void LoadBackups(string? selected = null)
    {
        selected ??= (backups.SelectedItem as DirectoryInfo)?.FullName;
        backups.ItemsSource = ClassIslandDataImporter.ListBackups(host.DataDirectory)
            .Select(path => new DirectoryInfo(path)).ToArray();
        backups.SelectedItem = backups.Items.Cast<DirectoryInfo>().FirstOrDefault(x => x.FullName == selected);
    }

    private void Add(Panel panel, string caption, Func<CancellationToken, Task> action)
    {
        var button = new Button { Content = caption, Margin = new Thickness(0, 0, 10, 10),
            Padding = new Thickness(14, 8, 14, 8), MinHeight = 40 };
        button.Click += async (_, _) => await Run(action);
        panel.Children.Add(button);
    }

    private async Task Run(Func<CancellationToken, Task> action)
    {
        if (operation is not null || host.IsBusy) return;
        using var current = new CancellationTokenSource();
        operation = current;
        message = null;
        Refresh();
        try { await action(current.Token); }
        catch (OperationCanceledException)
        {
            message = "操作已取消。" + (host.RequiresRestart ? "请重启 ExusiAI 后再打开 ClassIsland。" : "");
        }
        catch (Exception error) { message = error.GetBaseException().Message; }
        finally { operation = null; Refresh(); }
    }

    private void OnStateChanged(object? sender, EventArgs args)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke((Action)(() => { if (IsLoaded) Refresh(); }));
    }

    private void Refresh()
    {
        var busy = operation is not null || host.IsBusy;
        controls.IsEnabled = !busy;
        cancel.IsEnabled = operation is { IsCancellationRequested: false };
        status.Text = busy ? "正在处理 ClassIsland 操作，请稍候。取消后会等待安全清理完成。"
            : (host.LastStartupError is { } error
                ? $"ClassIsland 操作失败：{error}" + (host.RequiresRestart ? " 请重启 ExusiAI 后再次打开。" : "")
                : host.RequiresRestart ? "ClassIsland 已停止。请重启 ExusiAI 后再次打开。"
                : host.IsStopped ? "尚未启动。选择下方操作即可打开 ClassIsland。"
                : host.IsVisible ? "原版信息岛正在显示。" : "原版信息岛已隐藏，后台服务仍在运行。");
        if (!busy && message is not null) status.Text += $"\n上次操作：{message}";
    }
}
