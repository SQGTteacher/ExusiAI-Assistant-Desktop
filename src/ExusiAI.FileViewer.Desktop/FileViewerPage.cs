using System.Collections.ObjectModel;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Xml;
using ExusiAI.FileViewer.Core;
using Microsoft.Win32;
using SlideEllipse = System.Windows.Shapes.Ellipse;
using SlideLine = System.Windows.Shapes.Line;

namespace ExusiAI.FileViewer.Desktop;

internal sealed partial class FileViewerPage : UserControl, IDisposable
{
    private const int InitialDocumentPages = 20;
    private const int ApproximateTextCharactersPerPage = 3_000;
    private const int MaximumTextPreviewCharacters = InitialDocumentPages * ApproximateTextCharactersPerPage;
    private const int MaximumPrintCharacters = 2 * 1024 * 1024;
    private const int MaximumPagePreviewCharacters = MaximumTextPreviewCharacters;
    private const int SlideThumbnailBatchSize = 16;

    private FileViewerProviderRegistry? providers;

    private FileViewerProviderRegistry Providers => providers ??= new(new IFileViewerProvider[]
    {
        new TextFileViewerProvider(),
        new RtfFileViewerProvider(),
        new PdfFileViewerProvider(),
        new LegacyDocFileViewerProvider(),
        new CsvFileViewerProvider(),
        new DocxFileViewerProvider(),
        new XlsxFileViewerProvider(),
        new PptxFileViewerProvider(),
        new LegacyPptFileViewerProvider(),
        new VideoFileViewerProvider()
    });

    private readonly VideoPreviewControl videoPreview = new() { Visibility = Visibility.Collapsed };
    private string? embeddedVideoPath;
    private bool embeddedVideoLoading;
    private Task? activeOpenOperation;
    private bool shuttingDown;
    private int openGeneration;
    private bool pdfViewportLoading;
    private bool pdfViewportPending;

    private readonly RecentFilesStore recentFilesStore = new();
    private readonly ViewerSettings settings;
    private readonly ObservableCollection<SearchResultOption> searchResults = [];
    private readonly ObservableCollection<SlideThumbnailOption> slideThumbnails = [];
    private readonly ObservableCollection<MarkdownOutlineOption> markdownOutline = [];
    private readonly Dictionary<int, Block> markdownBlocksByLine = [];
    private IReadOnlyList<RecentFileEntry> recentEntries = [];

    private readonly TextBlock title = new()
    {
        FontSize = 19,
        FontWeight = FontWeights.SemiBold,
        Text = "尚未打开文件",
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private readonly TextBlock documentMeta = new()
    {
        FontSize = 11,
        Opacity = 0.7,
        Text = "安全只读查看器",
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private readonly TextBlock status = new()
    {
        FontSize = 11,
        Opacity = 0.72,
        Text = "TXT · Markdown · RTF · CSV/TSV · DOC/DOCX · XLSX · PPT/PPTX · PDF · 视频",
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly TextBlock textStatistics = new()
    {
        FontSize = 11,
        Opacity = 0.72,
        Margin = new Thickness(16, 0, 16, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed
    };

    private readonly TextBox textPreview = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        AcceptsTab = true,
        TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = 15,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Padding = new Thickness(28, 24, 28, 32),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Visibility = Visibility.Collapsed
    };

    private readonly FlowDocumentScrollViewer markdownPreview = new()
    {
        IsToolBarVisible = false,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Visibility = Visibility.Collapsed
    };

    private readonly DocumentViewer pagePreview = new()
    {
        Visibility = Visibility.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch
    };

    private const int PdfPageBatchSize = 4;
    private readonly StackPanel pdfPagesPanel = new();
    private int pdfLastLoadedPage;
    private bool pdfBatchLoading;

    private readonly ScrollViewer pdfPageScroll;

    private readonly TextBlock slideTitle = new()
    {
        FontSize = 30,
        FontWeight = FontWeights.SemiBold,
        LineHeight = 39,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 20),
        Visibility = Visibility.Collapsed
    };

    private readonly TextBlock slideBody = new()
    {
        FontSize = 20,
        LineHeight = 32,
        TextWrapping = TextWrapping.Wrap
    };

    private readonly TextBlock slideEmpty = new()
    {
        FontSize = 16,
        Opacity = 0.65,
        Text = "此页没有可提取的文本内容。",
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed
    };

    private readonly Canvas slideVisualCanvas = new()
    {
        Width = 960,
        Height = 540,
        ClipToBounds = true,
        Visibility = Visibility.Collapsed
    };

    private readonly ScrollViewer slideScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Visibility = Visibility.Collapsed
    };

    private readonly TablePreviewGrid tablePreview = new() { Visibility = Visibility.Collapsed };
    private readonly ListBox searchResultList;
    private readonly ListBox slideThumbnailList;
    private readonly ListBox markdownOutlineList;

    private readonly Border searchPane = new()
    {
        Width = 310,
        Margin = new Thickness(0, 16, 16, 16),
        Padding = new Thickness(14),
        CornerRadius = new CornerRadius(10),
        Visibility = Visibility.Collapsed
    };
    private readonly StackPanel documentInfoContent = new();
    private readonly Border documentInfoPane = new()
    {
        Width = 330,
        Margin = new Thickness(0, 16, 16, 16),
        Padding = new Thickness(18),
        CornerRadius = new CornerRadius(10),
        Visibility = Visibility.Collapsed
    };
    private readonly StackPanel welcomeContent = new();
    private readonly Border welcomePanel;
    private readonly TextBlock modeChipText = new()
    {
        Text = "只读",
        FontSize = 11,
        FontWeight = FontWeights.SemiBold
    };

    private readonly Button saveButton = CreateSecondaryButton("保存");
    private readonly Button saveAsButton = CreateSecondaryButton("另存为");
    private readonly Button editButton = CreateSecondaryButton("启用编辑");
    private readonly Button replaceTextButton = CreateSecondaryButton("替换");
    private readonly Button sortLines = CreateSecondaryButton("行排序");
    private readonly Button uniqueLines = CreateSecondaryButton("行去重");
    private readonly Button removeBlankLines = CreateSecondaryButton("删除空行");
    private readonly Button undoButton = CreateSecondaryButton("撤销");
    private readonly Button redoButton = CreateSecondaryButton("重做");
    private readonly Button cutButton = CreateSecondaryButton("剪切");
    private readonly Button copyButton = CreateSecondaryButton("复制");
    private readonly Button pasteButton = CreateSecondaryButton("粘贴");
    private readonly Button selectAllButton = CreateSecondaryButton("全选");
    private readonly Button resetZoomButton = CreateSecondaryButton("重置缩放");
    private readonly Button loadMoreButton = CreateSecondaryButton("加载下一页");
    private readonly ComboBox lessonMode = new()
    {
        ItemsSource = new[] { "正计时", "倒计时 1 分", "倒计时 3 分", "倒计时 5 分", "倒计时 10 分", "倒计时 15 分" },
        SelectedIndex = 0, ToolTip = "切换模式会重新计时"
    };
    private readonly Button historyBack = CreateSecondaryButton("后退");
    private readonly Button historyForward = CreateSecondaryButton("前进");
    private readonly List<int> slideTrail = new();
    private int trailIndex = -1;
    private long slideRequest;
    private readonly LessonClock lessonClock = new();
    private readonly System.Windows.Threading.DispatcherTimer lessonTick = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Button lessonToggle = CreateSecondaryButton("开始计时");
    private readonly Button lessonReset = CreateSecondaryButton("归零");
    private readonly Button previousSlideButton = CreateSecondaryButton("上一页");
    private readonly Button nextSlideButton = CreateSecondaryButton("下一页");
    private readonly Button cancelButton = CreateSecondaryButton("取消");
    private readonly Button reloadButton = CreateSecondaryButton("重新加载");
    private readonly Button documentInfoButton = CreateSecondaryButton("文档信息");
    private readonly Button openFolderButton = CreateSecondaryButton("打开位置");
    private readonly Button copyPathButton = CreateSecondaryButton("复制路径");
    private readonly Button clearRecentButton = CreateSecondaryButton("清除最近记录");
    private readonly Button previousSearchButton = CreateSecondaryButton("上一项");
    private readonly Button nextSearchButton = CreateSecondaryButton("下一项");
    private readonly Button wrapTextButton = CreateSecondaryButton("自动换行");
    private readonly Button exportButton = CreateSecondaryButton("导出内容");
    private readonly Button printButton = CreateSecondaryButton("打印 / PDF");
    private readonly Button loadMoreSlidesButton = CreateSecondaryButton("更多幻灯片");
    private readonly Button goToLineButton = CreateSecondaryButton("转到行");
    private readonly Button markdownPreviewButton = CreateSecondaryButton("Markdown 预览");
    private readonly Button pageViewButton = CreateSecondaryButton("页面视图");
    private readonly Button pageOrientationButton = CreateSecondaryButton("纵向页面");
    private readonly Button pageSpreadButton = CreateSecondaryButton("单页");
    private readonly TextBox goToLineBox = new() { Name = "GoToLocation", Width = 76, ToolTip = "输入文本行号并按 Enter" };
    private readonly Border slideNavigationPane = new()
    {
        Width = 210,
        Margin = new Thickness(16, 16, 0, 16),
        Padding = new Thickness(10),
        CornerRadius = new CornerRadius(10),
        Visibility = Visibility.Collapsed
    };
    private readonly TextBlock navigationPaneTitle = new()
    {
        FontSize = 15,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(5, 3, 5, 10)
    };
    private readonly TextBox slideNumberBox = new() { Width = 56, ToolTip = "输入幻灯片页码并按 Enter" };
    private readonly TextBox searchBox = new() { Name = "SearchQuery", Width = 230, MaxLength = 512, ToolTip = "搜索当前文档或当前工作表（最多 512 字符）" };
    private readonly TextBox recentQuery = new() { Width = 128, MaxLength = 260, ToolTip = "文件名或路径，可用空格分隔关键词。Esc 清空" };
    private readonly Button recentCount = CreateSecondaryButton("筛选最近");
    private readonly ComboBox recentFilesBox = new() { Width = 205, ToolTip = "最近打开" };
    private readonly ComboBox worksheetBox = new() { Width = 170, ToolTip = "切换工作表", Visibility = Visibility.Collapsed };
    private readonly Slider zoom = new()
    {
        Minimum = 11,
        Maximum = 28,
        Value = 15,
        Width = 112,
        TickFrequency = 1,
        IsSnapToTickEnabled = true
    };
    private readonly Slider pageJumpSlider = new()
    {
        Minimum = 1,
        Maximum = InitialDocumentPages,
        Value = 1,
        Width = 180,
        TickFrequency = 1,
        IsSnapToTickEnabled = true,
        Visibility = Visibility.Collapsed,
        ToolTip = "跳转到当前分页工作集中的页面"
    };
    private readonly TextBlock pageJumpLabel = new()
    {
        Text = "1 / 1",
        FontSize = 11,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed
    };
    private bool changingPageJump;

    private CancellationTokenSource? loadCancellation;
    private CancellationTokenSource? operationCancellation;
    private CancellationTokenSource? pageNavigationCancellation;
    private ViewerDocument? document;
    private IAsyncEnumerator<TabularPage>? tablePages;
    private readonly SemaphoreSlim tableGate = new(1, 1);
    private readonly CheckBox matchCase = new() { Content = "区分大小写", VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox wholeCell = new() { Name = "WholeCell", Content = "整格匹配", VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly TextBlock resultsTitle = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private int searchGeneration;
    private CancellationTokenSource? tableJump;
    private int tableJumpGeneration;
    private CancellationTokenSource? searchCancellation;
    private int currentSlideNumber;
    private bool disposed;
    private bool changingWorksheet;
    private bool loadingTextPreview;
    private bool textPreviewFullyLoaded;
    private bool isDirty;
    private bool externalChangePending;
    private bool changingSlideThumbnailSelection;
    private bool isMarkdownDocument;
    private bool markdownPreviewMode;
    private bool pagePreviewMode;
    private bool landscapePages;
    private bool twoPageSpread;
    private MarkdownParseResult? markdownParseResult;
    private ImmutableArray<byte> richTextData = [];
    private FileSystemWatcher? fileWatcher;
    private DateTime lastKnownWriteTimeUtc;
    private readonly System.Windows.Threading.DispatcherTimer statisticsTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(250)
    };
    private Action? showHomeCommands;
    private Action? showViewCommands;
    private Border? topBar;
    private Border? bottomBar;
    private Border? documentCanvas;

    public event EventHandler<string>? DocumentOpened;
    public event EventHandler? DocumentClosed;
    public bool HasDocument => document is not null;
    internal bool CanGoToLocation => document is ITextPreviewDocument or ITabularPreviewDocument;
    public bool CanNavigateSlides => document is ISlidePreviewDocument or IPagedPreviewDocument;

    public FileViewerPage(ViewerSettings settings)
    {
        this.settings = settings;
        tablePreview.LoadRequested += async () => await RunTableActionAsync(false);
        tablePreview.ExportRequested += async () => await RunTableActionAsync(true);
        videoPreview.BackRequested += (_, _) =>
        {
            CloseVideo();
            slideScroll.Visibility = Visibility.Visible;
        };
        zoom.Value = Math.Clamp(15 * settings.DefaultZoomPercent / 100d, zoom.Minimum, zoom.Maximum);
        SetResourceReference(BackgroundProperty, "AppBackgroundBrush");

        pdfPageScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Visibility = Visibility.Collapsed,
            Content = pdfPagesPanel
        };
        pdfPageScroll.ScrollChanged += async (_, args) =>
        {
            if (args.VerticalOffset + args.ViewportHeight >= args.ExtentHeight - 900)
                await LoadNextPdfBatchAsync();
            await RefreshPdfViewportAsync();
        };

        searchResultList = new ListBox
        {
            Name = "SearchMatches",
            ItemsSource = searchResults,
            DisplayMemberPath = nameof(SearchResultOption.DisplayText),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        VirtualizingPanel.SetIsVirtualizing(searchResultList, true);
        searchResultList.SelectionChanged += async (_, _) =>
        {
            if (searchResultList.SelectedItem is SearchResultOption result)
                await NavigateSearchResultAsync(result.Hit);
        };

        slideThumbnailList = new ListBox
        {
            ItemsSource = slideThumbnails,
            DisplayMemberPath = nameof(SlideThumbnailOption.DisplayText),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        VirtualizingPanel.SetIsVirtualizing(slideThumbnailList, true);
        VirtualizingPanel.SetVirtualizationMode(slideThumbnailList, VirtualizationMode.Recycling);
        slideThumbnailList.SelectionChanged += async (_, _) =>
        {
            if (changingSlideThumbnailSelection || slideThumbnailList.SelectedItem is not SlideThumbnailOption option) return;
            await NavigateSlideAsync(option.SlideNumber);
        };

        markdownOutlineList = new ListBox
        {
            ItemsSource = markdownOutline,
            DisplayMemberPath = nameof(MarkdownOutlineOption.DisplayText),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Visibility = Visibility.Collapsed
        };
        VirtualizingPanel.SetIsVirtualizing(markdownOutlineList, true);
        VirtualizingPanel.SetVirtualizationMode(markdownOutlineList, VirtualizationMode.Recycling);
        markdownOutlineList.SelectionChanged += (_, _) =>
        {
            if (markdownOutlineList.SelectedItem is not MarkdownOutlineOption option) return;
            NavigateMarkdownHeading(option);
        };

        welcomePanel = new Border { Child = BuildWelcomeShell() };
        welcomePanel.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");

        recentFilesBox.DisplayMemberPath = nameof(RecentFileEntry.DisplayName);
        recentFilesBox.SelectionChanged += async (_, _) =>
        {
            if (recentFilesBox.SelectedItem is not RecentFileEntry recent) return;
            recentFilesBox.SelectedIndex = -1;
            if (File.Exists(recent.Path))
            {
                await OpenAsync(recent.Path);
            }
            else
            {
                await recentFilesStore.RemoveAsync(recent.Path);
                await RefreshRecentFilesAsync();
                status.Text = "最近文件已不存在，已从列表移除。";
            }
        };

        worksheetBox.SelectionChanged += async (_, _) =>
        {
            if (changingWorksheet || worksheetBox.SelectedIndex < 0) return;
            var index = worksheetBox.SelectedIndex;
            searchGeneration++;
            searchCancellation?.Cancel();
            searchResults.Clear();
            searchPane.Visibility = Visibility.Collapsed;
            await WithTableReaderAsync(() => SelectWorksheetAsync(index));
        };

        foreach (var button in new[]
                 {
                     saveButton, saveAsButton, editButton, undoButton, redoButton,
                     cutButton, copyButton, pasteButton, selectAllButton
                 })
        {
            button.Visibility = Visibility.Collapsed;
        }

        saveButton.IsEnabled = false;
        saveButton.Click += async (_, _) => await SaveCurrentDocumentAsync();
        saveAsButton.Click += async (_, _) => await SaveAsCurrentDocumentAsync();
        editButton.Click += async (_, _) =>
        {
            if (document is StreamingCsvDocument or IWorkbookPreviewDocument) await EditSourceTableAsync();
            else ToggleTextEditing();
        };
        undoButton.Click += (_, _) => ApplicationCommands.Undo.Execute(null, textPreview);
        redoButton.Click += (_, _) => ApplicationCommands.Redo.Execute(null, textPreview);
        cutButton.Click += (_, _) => ApplicationCommands.Cut.Execute(null, textPreview);
        copyButton.Click += (_, _) => ApplicationCommands.Copy.Execute(null, textPreview);
        pasteButton.Click += (_, _) => ApplicationCommands.Paste.Execute(null, textPreview);
        selectAllButton.Click += (_, _) => ApplicationCommands.SelectAll.Execute(null, textPreview);
        resetZoomButton.Click += (_, _) => ResetZoom();
        reloadButton.Click += async (_, _) => await ReloadCurrentDocumentAsync();
        documentInfoButton.Click += (_, _) => ToggleDocumentInfo();
        openFolderButton.Click += (_, _) => OpenCurrentFileLocation();
        copyPathButton.Click += (_, _) => CopyCurrentFilePath();
        clearRecentButton.Click += async (_, _) => await ClearRecentFilesAsync();
        previousSearchButton.Click += async (_, _) => await NavigateSearchSelectionAsync(-1);
        nextSearchButton.Click += async (_, _) => await NavigateSearchSelectionAsync(1);
        wrapTextButton.Click += (_, _) => ToggleTextWrapping();
        exportButton.Click += async (_, _) => await ExportCurrentDocumentAsync();
        printButton.Click += (_, _) => PrintCurrentView();
        loadMoreSlidesButton.Click += async (_, _) => await LoadMoreSlideThumbnailsAsync();
        goToLineButton.Click += async (_, _) => await GoToLocationAsync();
        markdownPreviewButton.Click += (_, _) => ToggleMarkdownPreview();
        pageViewButton.Click += (_, _) => TogglePagePreview();
        pageOrientationButton.Click += (_, _) => TogglePageOrientation();
        pageSpreadButton.Click += (_, _) => TogglePageSpread();
        goToLineBox.KeyDown += async (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            await GoToLocationAsync();
        };
        reloadButton.IsEnabled = false;
        documentInfoButton.IsEnabled = false;
        openFolderButton.IsEnabled = false;
        copyPathButton.IsEnabled = false;
        previousSearchButton.IsEnabled = false;
        nextSearchButton.IsEnabled = false;
        exportButton.IsEnabled = false;
        printButton.IsEnabled = false;
        loadMoreSlidesButton.IsEnabled = false;
        goToLineBox.Visibility = Visibility.Collapsed;
        goToLineButton.Visibility = Visibility.Collapsed;
        markdownPreviewButton.Visibility = Visibility.Collapsed;
        pageViewButton.Visibility = Visibility.Collapsed;
        pageOrientationButton.Visibility = Visibility.Collapsed;
        pageSpreadButton.Visibility = Visibility.Collapsed;
        pageJumpSlider.Visibility = Visibility.Collapsed;
        pageJumpLabel.Visibility = Visibility.Collapsed;

        statisticsTimer.Tick += (_, _) =>
        {
            statisticsTimer.Stop();
            UpdateTextStatistics();
        };

        textPreview.TextChanged += (_, _) =>
        {
            if (loadingTextPreview || textPreview.IsReadOnly || document is not IEditableTextDocument)
                return;

            isDirty = true;
            InvalidateSearch();
            UpdateEditingUi();
            ScheduleTextStatistics();
        };
        textPreview.SelectionChanged += (_, _) => ScheduleTextStatistics();

        var slideSurface = new Border
        {
            MaxWidth = 1040,
            MinHeight = 420,
            Margin = new Thickness(24),
            Padding = new Thickness(56, 46, 56, 54),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        slideSurface.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        slideSurface.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        slideSurface.BorderThickness = new Thickness(1);

        var slideContent = new StackPanel();
        slideContent.Children.Add(new Viewbox
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = slideVisualCanvas
        });
        slideContent.Children.Add(slideTitle);
        slideContent.Children.Add(slideBody);
        slideContent.Children.Add(slideEmpty);
        slideSurface.Child = slideContent;
        slideScroll.Content = slideSurface;

        cancelButton.IsEnabled = false;
        cancelButton.Click += (_, _) =>
        {
            if (operationCancellation is not null) operationCancellation.Cancel();
            else if (tableJump is not null) tableJump.Cancel();
            else if (searchCancellation is not null) searchCancellation.Cancel();
            else loadCancellation?.Cancel();
        };

        loadMoreButton.Visibility = Visibility.Collapsed;
        loadMoreButton.IsEnabled = false;
        loadMoreButton.Click += async (_, _) => await WithTableReaderAsync(LoadNextTablePageAsync);

        previousSlideButton.Visibility = Visibility.Collapsed;
        nextSlideButton.Visibility = Visibility.Collapsed;
        slideNumberBox.Visibility = Visibility.Collapsed;
        previousSlideButton.Click += async (_, _) => await NavigateSlideAsync(currentSlideNumber - 1);
        nextSlideButton.Click += async (_, _) => await NavigateSlideAsync(currentSlideNumber + 1);
        slideNumberBox.KeyDown += async (_, args) =>
        {
            if (args.Key == Key.Enter && int.TryParse(slideNumberBox.Text, out var target))
                await NavigateSlideAsync(target);
        };

        zoom.ValueChanged += (_, _) => ApplyZoom();
        pageJumpSlider.ValueChanged += async (_, _) =>
        {
            if (changingPageJump) return;
            var target = Math.Max(1, (int)Math.Round(pageJumpSlider.Value));
            if (document is IPagedPreviewDocument)
                await NavigateDocumentPageAsync(target, debounce: true);
            else if (pagePreviewMode)
                pagePreview.GoToPage(target);
            else
                return;
            pageJumpLabel.Text = $"{target:N0} / {pageJumpSlider.Maximum:N0}";
        };
        ApplyZoom();

        Content = BuildLayout();

        Loaded += async (_, _) =>
        {
            await RefreshRecentFilesAsync();
            await RefreshWelcomeAsync();
        };
        Unloaded += (_, _) => { StopShow(); loadCancellation?.Cancel(); };
    }

    private FrameworkElement BuildLayout()
    {
        var openButton = CreatePrimaryButton("打开");
        openButton.MinWidth = 78;
        openButton.Click += OpenButton_OnClick;

        var searchButton = CreateSecondaryButton("搜索");
        searchBox.TextChanged += (_, _) => InvalidateSearch();
        foreach (var option in new[] { matchCase, wholeCell })
        {
            option.Checked += (_, _) => InvalidateSearch();
            option.Unchecked += (_, _) => InvalidateSearch();
        }
        searchButton.Click += async (_, _) => await SearchCurrentDocumentAsync();
        searchBox.KeyDown += async (_, args) =>
        {
            if (args.Key == Key.Enter) await SearchCurrentDocumentAsync();
        };

        var closeSearchButton = CreateSecondaryButton("关闭结果");
        closeSearchButton.Click += (_, _) => searchPane.Visibility = Visibility.Collapsed;

        var top = new Border
        {
            Padding = new Thickness(18, 10, 18, 10),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        top.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        top.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        topBar = top;

        var topGrid = new Grid();
        topGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        topGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        topGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var titleRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition());
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var identity = new StackPanel();
        identity.Children.Add(title);
        identity.Children.Add(documentMeta);
        titleRow.Children.Add(identity);

        var safetyChip = new Border
        {
            Padding = new Thickness(9, 4, 9, 4),
            CornerRadius = new CornerRadius(12),
            Child = modeChipText
        };
        safetyChip.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
        Grid.SetColumn(safetyChip, 1);
        titleRow.Children.Add(safetyChip);

        var fileTabButton = CreateRibbonTabButton("文件");
        var homeTabButton = CreateRibbonTabButton("开始");
        var viewTabButton = CreateRibbonTabButton("查看");

        var tabRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 5)
        };
        tabRow.Children.Add(fileTabButton);
        tabRow.Children.Add(homeTabButton);
        tabRow.Children.Add(viewTabButton);

        var fileCommands = new WrapPanel { Orientation = Orientation.Horizontal };
        AddCommand(fileCommands, openButton);
        AddCommand(fileCommands, recentCount);
        AddCommand(fileCommands, recentQuery);
        AddCommand(fileCommands, recentFilesBox);
        recentCount.ToolTip = "点击清空筛选并输入新关键词";
        recentCount.Click += (_, _) => { recentQuery.Clear(); recentQuery.Focus(); };
        recentQuery.TextChanged += (_, _) => FilterRecentFiles();
        recentQuery.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { recentQuery.Clear(); e.Handled = true; }
            if (e.Key == Key.Enter && recentFilesBox.HasItems)
            {
                recentFilesBox.Focus();
                recentFilesBox.IsDropDownOpen = true;
                e.Handled = true;
            }
        };
        AddCommand(fileCommands, saveButton);
        AddCommand(fileCommands, saveAsButton);
        AddCommand(fileCommands, reloadButton);
        AddCommand(fileCommands, documentInfoButton);
        AddCommand(fileCommands, openFolderButton);
        AddCommand(fileCommands, copyPathButton);
        AddCommand(fileCommands, clearRecentButton);
        AddCommand(fileCommands, exportButton);
        AddCommand(fileCommands, printButton);

        var homeCommands = new WrapPanel { Orientation = Orientation.Horizontal };
        AddCommand(homeCommands, editButton);
        AddCommand(homeCommands, undoButton);
        AddCommand(homeCommands, replaceTextButton);
        replaceTextButton.ToolTip = "查找替换 · Ctrl+H";
        replaceTextButton.Click += (_, _) => ReplaceText();
        AddCommand(homeCommands, sortLines);
        sortLines.Content = "行排序与编号";
        sortLines.ToolTip = "处理选区或全文，跳过空白行编号，移除格式为「数字. 空格」的行首编号";
        var orderMenu = new ContextMenu { PlacementTarget = sortLines, Placement = PlacementMode.Bottom };
        foreach (var label in new[] { "升序", "降序", "反转行序" })
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => TransformLines(input => LineOrdering.Apply(input, label == "降序", label == "反转行序"));
            orderMenu.Items.Add(item);
        }
        orderMenu.Items.Add(new Separator());
        var numberLines = new MenuItem { Header = "添加编号（跳过空白行）" };
        var stripNumbers = new MenuItem { Header = "移除行首编号（1. ）" };
        numberLines.Click += (_, _) => TransformLines(input => LineNumbers.Apply(input, false));
        stripNumbers.Click += (_, _) => TransformLines(input => LineNumbers.Apply(input, true));
        orderMenu.Items.Add(numberLines);
        orderMenu.Items.Add(stripNumbers);
        sortLines.Click += (_, _) => orderMenu.IsOpen = true;
        AddCommand(homeCommands, uniqueLines);
        AddCommand(homeCommands, removeBlankLines);
        uniqueLines.Click += (_, _) => CleanLines(true);
        removeBlankLines.Click += (_, _) => CleanLines(false);
        uniqueLines.ToolTip = removeBlankLines.ToolTip = "处理选中文本，未选中时处理全文，可撤销";
        AddCommand(homeCommands, redoButton);
        AddCommand(homeCommands, cutButton);
        AddCommand(homeCommands, copyButton);
        AddCommand(homeCommands, pasteButton);
        AddCommand(homeCommands, selectAllButton);
        AddCommand(homeCommands, searchBox);
        AddCommand(homeCommands, matchCase);
        AddCommand(homeCommands, wholeCell);
        AddCommand(homeCommands, searchButton);
        AddCommand(homeCommands, previousSearchButton);
        AddCommand(homeCommands, nextSearchButton);

        var viewCommands = new WrapPanel { Orientation = Orientation.Horizontal };
        AddCommand(viewCommands, worksheetBox);
        AddCommand(viewCommands, previousSlideButton);
        AddCommand(viewCommands, slideNumberBox);
        AddCommand(viewCommands, nextSlideButton);
        lessonMode.SelectionChanged += (_, _) => ResetLessonTime();
        lessonTick.Tick += (_, _) => ShowLessonTime();
        lessonToggle.Click += (_, _) =>
        {
            if (LessonDuration > TimeSpan.Zero && lessonClock.Elapsed >= LessonDuration)
                lessonClock.Reset();
            lessonClock.Toggle();
            lessonTick.IsEnabled = lessonClock.Running;
            ShowLessonTime();
        };
        lessonReset.Click += (_, _) => ResetLessonTime();
        AddCommand(viewCommands, loadMoreButton);
        AddCommand(viewCommands, cancelButton);
        AddCommand(viewCommands, resetZoomButton);
        AddCommand(viewCommands, wrapTextButton);
        AddCommand(viewCommands, goToLineBox);
        AddCommand(viewCommands, goToLineButton);
        AddCommand(viewCommands, markdownPreviewButton);
        AddCommand(viewCommands, pageViewButton);
        AddCommand(viewCommands, pageOrientationButton);
        AddCommand(viewCommands, pageSpreadButton);
        AddCommand(viewCommands, pageJumpSlider);
        AddCommand(viewCommands, pageJumpLabel);

        var commandHost = new Grid { MinHeight = 36 };
        commandHost.Children.Add(fileCommands);
        commandHost.Children.Add(homeCommands);
        commandHost.Children.Add(viewCommands);

        void SelectRibbonTab(WrapPanel selected, Button selectedTab)
        {
            foreach (var group in new[] { fileCommands, homeCommands, viewCommands })
                group.Visibility = ReferenceEquals(group, selected) ? Visibility.Visible : Visibility.Collapsed;

            foreach (var tab in new[] { fileTabButton, homeTabButton, viewTabButton })
            {
                if (ReferenceEquals(tab, selectedTab))
                    tab.SetResourceReference(Button.BackgroundProperty, "AccentSoftBrush");
                else
                    tab.Background = Brushes.Transparent;
            }
        }

        fileTabButton.Click += (_, _) => SelectRibbonTab(fileCommands, fileTabButton);
        homeTabButton.Click += (_, _) => SelectRibbonTab(homeCommands, homeTabButton);
        viewTabButton.Click += (_, _) => SelectRibbonTab(viewCommands, viewTabButton);
        showHomeCommands = () => SelectRibbonTab(homeCommands, homeTabButton);
        showViewCommands = () => SelectRibbonTab(viewCommands, viewTabButton);
        SelectRibbonTab(homeCommands, homeTabButton);

        topGrid.Children.Add(titleRow);
        Grid.SetRow(tabRow, 1);
        topGrid.Children.Add(tabRow);
        Grid.SetRow(commandHost, 2);
        topGrid.Children.Add(commandHost);
        top.Child = topGrid;

        var canvas = new Border
        {
            Margin = new Thickness(16),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            ClipToBounds = true
        };
        canvas.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        canvas.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        documentCanvas = canvas;

        var contentGrid = new Grid();
        contentGrid.Children.Add(videoPreview);
        contentGrid.Children.Add(textPreview);
        contentGrid.Children.Add(markdownPreview);
        contentGrid.Children.Add(pagePreview);
        contentGrid.Children.Add(pdfPageScroll);
        contentGrid.Children.Add(tablePreview);
        // Keep timing controls outside the chrome hidden by F5 and outside the scrolling slide.
        var slideHost = new DockPanel();
        slideHost.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(Visibility))
        {
            Source = slideScroll, Mode = System.Windows.Data.BindingMode.OneWay
        });
        var timing = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        AddCommand(timing, showToggle);
        AddCommand(timing, showStop);
        showToggle.Click += async (_, _) => await ToggleShowAsync();
        showStop.Click += (_, _) => StopShow();
        AddCommand(timing, historyBack);
        AddCommand(timing, historyForward);
        historyBack.Click += async (_, _) => await FollowTrailAsync(-1);
        historyForward.Click += async (_, _) => await FollowTrailAsync(1);
        UpdateTrail();
        AddCommand(timing, lessonMode);
        AddCommand(timing, lessonToggle);
        AddCommand(timing, lessonReset);
        DockPanel.SetDock(timing, Dock.Bottom);
        slideHost.Children.Add(timing);
        slideHost.Children.Add(slideScroll);
        contentGrid.Children.Add(slideHost);
        contentGrid.Children.Add(welcomePanel);
        canvas.Child = contentGrid;

        var resultHeader = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };
        resultHeader.Children.Add(resultsTitle);
        DockPanel.SetDock(closeSearchButton, Dock.Right);
        resultHeader.Children.Add(closeSearchButton);

        var resultPanel = new Grid();
        resultPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        resultPanel.RowDefinitions.Add(new RowDefinition());
        resultPanel.Children.Add(resultHeader);
        Grid.SetRow(searchResultList, 1);
        resultPanel.Children.Add(searchResultList);
        searchPane.Child = resultPanel;
        searchPane.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        searchPane.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        searchPane.BorderThickness = new Thickness(1);

        documentInfoPane.Child = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = documentInfoContent
        };
        documentInfoPane.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        documentInfoPane.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        documentInfoPane.BorderThickness = new Thickness(1);

        var slideNavigationGrid = new Grid();
        slideNavigationGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        slideNavigationGrid.RowDefinitions.Add(new RowDefinition());
        slideNavigationGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        slideNavigationGrid.Children.Add(navigationPaneTitle);
        Grid.SetRow(slideThumbnailList, 1);
        slideNavigationGrid.Children.Add(slideThumbnailList);
        Grid.SetRow(markdownOutlineList, 1);
        slideNavigationGrid.Children.Add(markdownOutlineList);
        loadMoreSlidesButton.Margin = new Thickness(0, 10, 0, 0);
        Grid.SetRow(loadMoreSlidesButton, 2);
        slideNavigationGrid.Children.Add(loadMoreSlidesButton);
        slideNavigationPane.Child = slideNavigationGrid;
        slideNavigationPane.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        slideNavigationPane.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        slideNavigationPane.BorderThickness = new Thickness(1);

        var workspace = new Grid();
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        workspace.ColumnDefinitions.Add(new ColumnDefinition());
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        workspace.Children.Add(slideNavigationPane);
        Grid.SetColumn(canvas, 1);
        workspace.Children.Add(canvas);
        Grid.SetColumn(searchPane, 2);
        workspace.Children.Add(searchPane);
        Grid.SetColumn(documentInfoPane, 2);
        workspace.Children.Add(documentInfoPane);

        var bottom = new Border
        {
            MinHeight = 36,
            Padding = new Thickness(16, 6, 16, 6),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        bottom.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        bottom.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        bottomBar = bottom;

        var bottomGrid = new Grid();
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition());
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomGrid.Children.Add(status);
        Grid.SetColumn(textStatistics, 1);
        bottomGrid.Children.Add(textStatistics);

        var zoomPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        zoomPanel.Children.Add(new TextBlock
        {
            Text = "缩放",
            FontSize = 11,
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        zoomPanel.Children.Add(zoom);
        Grid.SetColumn(zoomPanel, 2);
        bottomGrid.Children.Add(zoomPanel);
        bottom.Child = bottomGrid;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(top);
        Grid.SetRow(workspace, 1);
        root.Children.Add(workspace);
        Grid.SetRow(bottom, 2);
        root.Children.Add(bottom);
        return root;
    }

    private FrameworkElement BuildWelcomeShell()
    {
        var shell = new Grid();
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(196) });
        shell.ColumnDefinitions.Add(new ColumnDefinition());

        var navigation = new Grid();
        navigation.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        navigation.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        navigation.RowDefinitions.Add(new RowDefinition());
        navigation.Children.Add(new TextBlock
        {
            Text = "ExusiAI Viewer",
            FontSize = 21,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(8, 0, 0, 26)
        });

        var home = CreateWelcomeNavigationButton("⌂", "主页", true);
        Grid.SetRow(home, 1);
        navigation.Children.Add(home);

        var open = CreateWelcomeNavigationButton("▱", "打开", false);
        open.Click += async (_, _) => await PickFileAsync();
        open.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(open, 2);
        navigation.Children.Add(open);

        var navigationSurface = new Border
        {
            Padding = new Thickness(18, 28, 18, 22),
            Child = navigation
        };
        navigationSurface.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        shell.Children.Add(navigationSurface);

        var scroll = new ScrollViewer
        {
            Padding = new Thickness(50, 32, 50, 42),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = welcomeContent
        };
        Grid.SetColumn(scroll, 1);
        shell.Children.Add(scroll);
        return shell;
    }

    private static Button CreateWelcomeNavigationButton(string glyph, string label, bool selected)
    {
        var content = new StackPanel { Margin = new Thickness(4, 12, 4, 12) };
        content.Children.Add(new TextBlock
        {
            Text = glyph,
            FontSize = 30,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 6)
        });
        content.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        var button = new Button
        {
            Content = content,
            MinHeight = 94,
            Margin = new Thickness(0, 0, 0, 10),
            BorderThickness = new Thickness(selected ? 2 : 1),
            Cursor = Cursors.Hand
        };
        button.SetResourceReference(Control.BackgroundProperty, selected ? "AccentSoftBrush" : "SurfaceBrush");
        button.SetResourceReference(Control.BorderBrushProperty, selected ? "AccentBrush" : "BorderBrush");
        return button;
    }

    private async void OpenButton_OnClick(object sender, RoutedEventArgs e) => await PickFileAsync();

    internal async Task PickFileAsync()
    {
        var picker = new OpenFileDialog
        {
            Title = "选择要预览的文件",
            Filter = "支持的文件|*.txt;*.md;*.markdown;*.rtf;*.csv;*.tsv;*.doc;*.docx;*.xlsx;*.ppt;*.pptx;*.pdf;*.mp4;*.m4v;*.mov;*.mkv;*.webm;*.avi;*.wmv;*.flv;*.mpg;*.mpeg|纯文本|*.txt|Markdown|*.md;*.markdown|RTF 文档|*.rtf|CSV / TSV|*.csv;*.tsv|Word 文档|*.doc;*.docx|Excel Open XML|*.xlsx|PowerPoint|*.ppt;*.pptx|PDF 文档|*.pdf|本地视频|*.mp4;*.m4v;*.mov;*.mkv;*.webm;*.avi;*.wmv;*.flv;*.mpg;*.mpeg|计划支持的旧版 Excel 文件|*.xls|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (picker.ShowDialog() == true) await OpenAsync(picker.FileName);
    }

    internal Task OpenFileAsync(string filePath) => OpenAsync(filePath);
    internal async Task<bool> ReturnHomeAsync()
    {
        if (!await ResolvePendingChangesAsync()) return false;
        await CloseDocumentAsync();
        await RefreshRecentFilesAsync();
        welcomePanel.Visibility = Visibility.Visible;
        await RefreshWelcomeAsync();
        title.Text = "尚未打开文件";
        documentMeta.Text = "安全只读查看器";
        status.Text = "TXT · Markdown · RTF · CSV/TSV · DOC/DOCX · XLSX · PPT/PPTX · PDF · 视频";
        DocumentClosed?.Invoke(this, EventArgs.Empty);
        return true;
    }
    internal Task SaveCurrentAsync() => SaveCurrentDocumentAsync();
    internal Task SaveAsCurrentAsync() => SaveAsCurrentDocumentAsync();
    internal Task ReloadCurrentAsync() => ReloadCurrentDocumentAsync();
    internal Task NavigateSearchAsync(bool previous) => NavigateSearchSelectionAsync(previous ? -1 : 1);
    internal void PrintCurrent() => PrintCurrentView();

    internal void FocusSearch()
    {
        if (!HasDocument) return;
        showHomeCommands?.Invoke();
        searchBox.Focus();
        searchBox.SelectAll();
    }

    internal void ZoomBy(double delta) => zoom.Value = Math.Clamp(zoom.Value + delta, zoom.Minimum, zoom.Maximum);
    internal void ResetZoom() => zoom.Value = Math.Clamp(15 * settings.DefaultZoomPercent / 100d, zoom.Minimum, zoom.Maximum);
    internal Task PreviousPageAsync()
    {
        if (pagePreviewMode) pagePreview.PreviousPage();
        if (document is IPagedPreviewDocument)
            return NavigateDocumentPageAsync(Math.Max(1, (int)pageJumpSlider.Value - 1), debounce: false);
        return pagePreviewMode ? Task.CompletedTask : NavigateSlideAsync(currentSlideNumber - 1);
    }

    internal Task NextPageAsync()
    {
        if (pagePreviewMode) pagePreview.NextPage();
        if (document is IPagedPreviewDocument paged)
            return NavigateDocumentPageAsync(Math.Min(paged.PageCount, (int)pageJumpSlider.Value + 1), debounce: false);
        return pagePreviewMode ? Task.CompletedTask : NavigateSlideAsync(currentSlideNumber + 1);
    }

    internal void FocusGoToLine()
    {
        if (!CanGoToLocation) return;
        if (pagePreviewMode) SetPagePreviewMode(false);
        if (isMarkdownDocument && markdownPreviewMode) SetMarkdownPreviewMode(false);
        showViewCommands?.Invoke();
        goToLineBox.Focus();
        goToLineBox.SelectAll();
    }

    internal void SetPresentationMode(bool enabled)
    {
        if (topBar is not null) topBar.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        if (bottomBar is not null) bottomBar.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        if (documentCanvas is not null)
        {
            documentCanvas.Margin = enabled ? new Thickness(0) : new Thickness(16);
            documentCanvas.CornerRadius = enabled ? new CornerRadius(0) : new CornerRadius(10);
            documentCanvas.BorderThickness = enabled ? new Thickness(0) : new Thickness(1);
        }
        searchPane.Visibility = Visibility.Collapsed;
        documentInfoPane.Visibility = Visibility.Collapsed;
        var hasNavigation = document is ISlidePreviewDocument || isMarkdownDocument && markdownOutline.Count > 0;
        slideNavigationPane.Visibility = enabled || !hasNavigation
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private Task OpenAsync(string filePath, bool skipPendingPrompt = false)
    {
        if (shuttingDown) return Task.CompletedTask;
        var previous = activeOpenOperation;
        var generation = ++openGeneration;
        if (previous is { IsCompleted: false }) loadCancellation?.Cancel();
        return activeOpenOperation = OpenQueuedAsync(filePath, skipPendingPrompt, previous, generation);
    }

    private async Task OpenQueuedAsync(string filePath, bool skipPendingPrompt, Task? previous, int generation)
    {
        if (previous is { IsCompleted: false }) await previous;
        if (shuttingDown || generation != openGeneration) return;
        await OpenDocumentCoreAsync(filePath, skipPendingPrompt);
    }

    private async Task OpenDocumentCoreAsync(string filePath, bool skipPendingPrompt)
    {
        if (operationCancellation is not null)
        {
            status.Text = "请先等待当前导出或导航加载完成，或点击取消。";
            return;
        }
        if (!skipPendingPrompt && !await ResolvePendingChangesAsync())
            return;

        await CloseDocumentAsync();

        loadingTextPreview = true;
        textPreview.Clear();
        loadingTextPreview = false;
        textPreview.IsReadOnly = true;
        textPreviewFullyLoaded = false;
        isDirty = false;
        tablePreview.Clear();
        slideTitle.Text = string.Empty;
        slideTitle.Visibility = Visibility.Collapsed;
        slideBody.Text = string.Empty;
        slideVisualCanvas.Children.Clear();
        slideVisualCanvas.Visibility = Visibility.Collapsed;
        slideEmpty.Visibility = Visibility.Collapsed;
        searchResults.Clear();
        slideThumbnails.Clear();
        markdownOutline.Clear();
        markdownBlocksByLine.Clear();
        markdownParseResult = null;
        richTextData = [];
        isMarkdownDocument = false;
        markdownPreviewMode = false;
        pagePreviewMode = false;
        pdfPageScroll.Visibility = Visibility.Collapsed;
        pdfPagesPanel.Children.Clear();
        pdfLastLoadedPage = 0;

        textPreview.Visibility = Visibility.Collapsed;
        markdownPreview.Visibility = Visibility.Collapsed;
        markdownPreview.Document = new FlowDocument();
        pagePreview.Visibility = Visibility.Collapsed;
        pagePreview.Document = null;
        pageViewButton.Visibility = Visibility.Collapsed;
        pageOrientationButton.Visibility = Visibility.Collapsed;
        pageSpreadButton.Visibility = Visibility.Collapsed;
        pageJumpSlider.Visibility = Visibility.Collapsed;
        pageJumpLabel.Visibility = Visibility.Collapsed;
        tablePreview.Visibility = Visibility.Collapsed;
        slideScroll.Visibility = Visibility.Collapsed;
        searchPane.Visibility = Visibility.Collapsed;
        documentInfoPane.Visibility = Visibility.Collapsed;

        loadMoreButton.Visibility = Visibility.Collapsed;
        previousSlideButton.Visibility = Visibility.Collapsed;
        nextSlideButton.Visibility = Visibility.Collapsed;
        slideNumberBox.Visibility = Visibility.Collapsed;
        worksheetBox.Visibility = Visibility.Collapsed;
        slideNavigationPane.Visibility = Visibility.Collapsed;
        slideThumbnailList.Visibility = Visibility.Collapsed;
        markdownOutlineList.Visibility = Visibility.Collapsed;

        currentSlideNumber = 0;
        welcomePanel.Visibility = Visibility.Collapsed;
        SetWelcomeChrome(false);
        loadCancellation = new CancellationTokenSource();
        cancelButton.IsEnabled = true;
        title.Text = Path.GetFileName(filePath);
        documentMeta.Text = "正在安全打开…";
        status.Text = "正在读取文件…";

        try
        {
            var timer = Stopwatch.StartNew();
            status.Text = "正在打开文件…";
            var openToken = loadCancellation.Token;
            var opened = await Providers.OpenAsync(filePath, cancellationToken: openToken);
            if (openToken.IsCancellationRequested || shuttingDown)
            {
                await opened.DisposeAsync();
                throw new OperationCanceledException(openToken);
            }
            document = opened;
            timer.Stop();

            if (settings.RememberRecentFiles)
            {
                await recentFilesStore.AddAsync(filePath, loadCancellation.Token);
                await RefreshRecentFilesAsync();
            }

            title.Text = document.Info.DisplayName;
            lastKnownWriteTimeUtc = File.GetLastWriteTimeUtc(document.Info.FilePath);
            externalChangePending = false;
            StartWatchingCurrentFile();
            DocumentOpened?.Invoke(this, document.Info.FilePath);
            documentMeta.Text = $"{document.Info.FormatName} · {FormatBytes(document.Info.Length)} · 打开 {timer.ElapsedMilliseconds:N0} ms";
            status.Text = "安全只读 · 不执行宏、脚本、外部链接或嵌入对象";

            switch (document)
            {
                case ILocalVideoDocument video:
                    videoPreview.Visibility = Visibility.Visible;
                    videoPreview.Open(video.FilePath);
                    status.Text = "本地视频 · 播放、暂停、拖动进度和音量";
                    break;

                case IRichTextPreviewDocument richText:
                    var richContent = await richText.ReadAsync(loadCancellation.Token);
                    richTextData = richContent.Data;
                    var richFlow = CreateRichTextFlowDocument();
                    var richRange = new TextRange(richFlow.ContentStart, richFlow.ContentEnd);
                    loadingTextPreview = true;
                    textPreview.Text = richRange.Text.TrimEnd('\r', '\n');
                    loadingTextPreview = false;
                    textPreviewFullyLoaded = true;
                    pageViewButton.Visibility = Visibility.Visible;
                    pageViewButton.IsEnabled = true;
                    SetPagePreviewMode(true);
                    UpdateTextStatistics();
                    status.Text = "RTF 安全分页视图 · 支持缩放、纵横纸张和单页/双页排版";
                    break;

                case ITextPreviewDocument text:
                    textPreview.Visibility = Visibility.Visible;
                    loadingTextPreview = true;
                    try
                    {
                        textPreviewFullyLoaded = await LoadTextPreviewAsync(text, loadCancellation.Token);
                    }
                    finally
                    {
                        loadingTextPreview = false;
                    }

                    if (document is IEditableTextDocument && textPreviewFullyLoaded)
                        status.Text = "TXT/Markdown 可编辑 · Ctrl+S 保存 · 保存采用同目录临时文件与原子替换";
                    else if (document is IEditableTextDocument)
                        status.Text = "超长文档仅保留开头约 20 页工作集；全文搜索与导出仍采用流式读取。";
                    var extension = Path.GetExtension(document.Info.FilePath);
                    isMarkdownDocument = extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                                         extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
                    if (isMarkdownDocument)
                    {
                        RenderMarkdownPreview();
                        SetMarkdownPreviewMode(true);
                    }
                    UpdateEditingUi();
                    UpdateTextStatistics();
                    pageViewButton.Visibility = Visibility.Visible;
                    pageViewButton.IsEnabled = textPreviewFullyLoaded && textPreview.Text.Length <= MaximumPagePreviewCharacters;
                    break;

                case IWorkbookPreviewDocument workbook:
                    tablePreview.Visibility = Visibility.Visible;
                    loadMoreButton.Visibility = Visibility.Visible;
                    changingWorksheet = true;
                    worksheetBox.ItemsSource = workbook.WorksheetNames;
                    worksheetBox.SelectedIndex = workbook.ActiveWorksheetIndex;
                    worksheetBox.Visibility = Visibility.Visible;
                    changingWorksheet = false;
                    tablePages = workbook.ReadPagesAsync(loadCancellation.Token).GetAsyncEnumerator(loadCancellation.Token);
                    await WithTableReaderAsync(LoadNextTablePageAsync);
                    break;

                case IPagedPreviewDocument paged:
                    pageJumpSlider.Visibility = Visibility.Visible;
                    pageJumpLabel.Visibility = Visibility.Visible;
                    changingPageJump = true;
                    pageJumpSlider.Minimum = 1;
                    pageJumpSlider.Maximum = paged.PageCount;
                    pageJumpSlider.Value = 1;
                    pageJumpLabel.Text = $"1 / {paged.PageCount:N0}";
                    changingPageJump = false;
                    pdfPageScroll.Visibility = Visibility.Visible;
                    pdfPagesPanel.Children.Clear();
                    pdfLastLoadedPage = 0;
                    await LoadNextPdfBatchAsync();
                    status.Text = $"{document.Info.FormatName} · 共 {paged.PageCount:N0} 页 · 页面按需加载";
                    break;

                case ITabularPreviewDocument table:
                    tablePreview.Visibility = Visibility.Visible;
                    loadMoreButton.Visibility = Visibility.Visible;
                    tablePages = table.ReadPagesAsync(loadCancellation.Token).GetAsyncEnumerator(loadCancellation.Token);
                    await WithTableReaderAsync(LoadNextTablePageAsync);
                    break;

                case ISlidePreviewDocument:
                    slideScroll.Visibility = Visibility.Visible;
                    slideNavigationPane.Visibility = Visibility.Visible;
                    navigationPaneTitle.Text = "幻灯片";
                    slideThumbnailList.Visibility = Visibility.Visible;
                    markdownOutlineList.Visibility = Visibility.Collapsed;
                    loadMoreSlidesButton.Visibility = Visibility.Visible;
                    previousSlideButton.Visibility = Visibility.Visible;
                    nextSlideButton.Visibility = Visibility.Visible;
                    slideNumberBox.Visibility = Visibility.Visible;
                    await NavigateSlideAsync(1);
                    await LoadMoreSlideThumbnailsAsync();
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            status.Text = "已取消加载。";
        }
        catch (UnsupportedFileFormatException exception)
        {
            await ShowOpenFailureAsync($"此格式尚未启用可靠 Provider。\n{exception.Message}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or XmlException)
        {
            await ShowOpenFailureAsync($"文件被安全拒绝：{exception.Message}");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await ShowOpenFailureAsync($"查看器无法打开此文件：{exception.Message}");
        }
        finally
        {
            loadingTextPreview = false;
            cancelButton.IsEnabled = false;
            UpdateEditingUi();
            UpdateDocumentCommandState();
        }
    }

    private async Task ShowOpenFailureAsync(string message)
    {
        await CloseDocumentAsync();
        await RefreshRecentFilesAsync();
        welcomePanel.Visibility = Visibility.Visible;
        await RefreshWelcomeAsync();
        var notice = new Border
        {
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 18),
            CornerRadius = new CornerRadius(8),
            Child = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13
            }
        };
        notice.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
        notice.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        notice.BorderThickness = new Thickness(1);
        welcomeContent.Children.Insert(Math.Min(2, welcomeContent.Children.Count), notice);
        status.Text = message.Replace(Environment.NewLine, " ", StringComparison.Ordinal);
        DocumentClosed?.Invoke(this, EventArgs.Empty);
        if (IsVisible) MessageBox.Show(message, "无法打开文件", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async Task<bool> LoadTextPreviewAsync(ITextPreviewDocument text, CancellationToken cancellationToken)
    {
        var complete = false;
        await foreach (var chunk in text.ReadChunksAsync(cancellationToken))
        {
            if (chunk.IsFinal)
            {
                complete = true;
                break;
            }

            var remaining = MaximumTextPreviewCharacters - textPreview.Text.Length;
            if (remaining <= 0)
            {
                status.Text = "已载入开头约 20 页；剩余内容不驻留内存。";
                break;
            }

            textPreview.AppendText(chunk.Text.Length <= remaining ? chunk.Text : chunk.Text[..remaining]);
            if (chunk.Text.Length > remaining)
            {
                status.Text = "已载入开头约 20 页；剩余内容不驻留内存。";
                break;
            }

            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        }

        textPreview.ScrollToHome();
        return complete;
    }

    // Reading and disposing an async page iterator must never overlap, including during search jumps.
    private async Task WithTableReaderAsync(Func<Task> action, int? search = null)
    {
        var owner = loadCancellation;
        if (owner is null) return;
        await tableGate.WaitAsync();
        try
        {
            if (owner != loadCancellation || owner.IsCancellationRequested || (search.HasValue && search != searchGeneration)) return;
            worksheetBox.IsEnabled = false;
            await action();
        }
        finally
        {
            worksheetBox.IsEnabled = true;
            tableGate.Release();
        }
    }

    private async Task LoadNextTablePageAsync()
    {
        if (tablePages is null) return;

        loadMoreButton.IsEnabled = false;
        cancelButton.IsEnabled = true;
        try
        {
            if (!await tablePages.MoveNextAsync())
            {
                loadMoreButton.Visibility = Visibility.Collapsed;
                return;
            }

            var page = tablePages.Current;
            tablePreview.Append(page);

            status.Text = $"已加载 {tablePreview.RowCount:N0} 行 · 分页读取 · 回收式虚拟化";
            loadMoreButton.Visibility = page.IsFinal ? Visibility.Collapsed : Visibility.Visible;
            loadMoreButton.IsEnabled = !page.IsFinal;
        }
        catch (OperationCanceledException)
        {
            status.Text = "已取消加载。";
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or XmlException)
        {
            loadMoreButton.Visibility = Visibility.Collapsed;
            status.Text = $"表格被安全拒绝：{exception.Message}";
        }
        finally
        {
            cancelButton.IsEnabled = false;
            UpdateDocumentCommandState();
        }
    }

    private async Task SelectWorksheetAsync(int index)
    {
        if (document is not IWorkbookPreviewDocument workbook || loadCancellation is null) return;
        var token = loadCancellation.Token;
        changingWorksheet = true;
        try
        {
            if (tablePages is not null) await tablePages.DisposeAsync();
            tablePages = null;
            tablePreview.Clear();
            if (token.IsCancellationRequested) return;
            workbook.SelectWorksheet(index);
            tablePages = workbook.ReadPagesAsync(token).GetAsyncEnumerator(token);
            loadMoreButton.Visibility = Visibility.Visible;
            await LoadNextTablePageAsync();
            documentMeta.Text = $"XLSX · {workbook.WorksheetNames[index]} · 工作表 {index + 1:N0} / {workbook.WorksheetNames.Count:N0}";
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException)
        {
            status.Text = $"无法切换工作表：{exception.Message}";
        }
        finally
        {
            changingWorksheet = false;
        }
    }

    private void UpdateTrail()
    {
        historyBack.IsEnabled = trailIndex > 0;
        historyForward.IsEnabled = trailIndex >= 0 && trailIndex + 1 < slideTrail.Count;
        historyBack.ToolTip = historyBack.IsEnabled ? $"返回第 {slideTrail[trailIndex - 1]} 页" : "没有更早的位置";
        historyForward.ToolTip = historyForward.IsEnabled ? $"前往第 {slideTrail[trailIndex + 1]} 页" : "没有后续位置";
    }

    private Task FollowTrailAsync(int offset)
    {
        int index = trailIndex + offset;
        return index >= 0 && index < slideTrail.Count
            ? NavigateSlideAsync(slideTrail[index], index) : Task.CompletedTask;
    }

    private async Task<bool> NavigateSlideAsync(int slideNumber, int? historyIndex = null, CancellationToken? automatic = null)
    {
        if (automatic is null) StopShow();
        if (document is not ISlidePreviewDocument slides || loadCancellation is null) return false;
        if (operationCancellation is not null)
        {
            status.Text = "请先等待当前导出或缩略导航加载完成，或点击取消。";
            return false;
        }

        if (slideNumber < 1 || slideNumber > slides.SlideCount)
        {
            status.Text = $"页码范围为 1–{slides.SlideCount:N0}。";
            slideNumberBox.Text = currentSlideNumber > 0
                ? currentSlideNumber.ToString(CultureInfo.CurrentCulture)
                : string.Empty;
            return false;
        }

        var request = ++slideRequest;
        historyBack.IsEnabled = historyForward.IsEnabled = false;
        previousSlideButton.IsEnabled = false;
        nextSlideButton.IsEnabled = false;
        slideNumberBox.IsEnabled = false;
        cancelButton.IsEnabled = true;

        try
        {
            var timer = Stopwatch.StartNew();
            var slide = await slides.ReadSlideAsync(slideNumber, loadCancellation.Token);
            timer.Stop();

            if (automatic?.IsCancellationRequested == true || request != slideRequest || !ReferenceEquals(document, slides) || disposed) return false;
            currentSlideNumber = slide.SlideNumber;
            slideNumberBox.Text = slide.SlideNumber.ToString(CultureInfo.CurrentCulture);
            RenderSlide(slide);
            AnimateSlideTransition(slide.Transition);
            trailIndex = SlideTrail.Record(slideTrail, trailIndex, currentSlideNumber, historyIndex);
            var thumbnail = slideThumbnails.FirstOrDefault(item => item.SlideNumber == currentSlideNumber);
            if (thumbnail is not null)
            {
                changingSlideThumbnailSelection = true;
                slideThumbnailList.SelectedItem = thumbnail;
                slideThumbnailList.ScrollIntoView(thumbnail);
                changingSlideThumbnailSelection = false;
            }

            documentMeta.Text = $"{document.Info.FormatName} · 幻灯片 {slide.SlideNumber:N0} / {slides.SlideCount:N0}";
            status.Text = $"切页 {timer.ElapsedMilliseconds:N0} ms · 相邻页后台预热 · 有界缓存";
            _ = PrewarmAdjacentSlidesAsync(slides, slide.SlideNumber, loadCancellation.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            if (request == slideRequest) status.Text = "已取消加载。";
        }
        catch (InvalidDataException exception)
        {
            if (request == slideRequest) status.Text = $"PPTX 被安全拒绝：{exception.Message}";
        }
        finally
        {
            if (request == slideRequest && ReferenceEquals(document, slides) && !disposed)
            {
                UpdateTrail();
                cancelButton.IsEnabled = false;
                slideNumberBox.IsEnabled = true;
                previousSlideButton.IsEnabled = currentSlideNumber > 1;
                nextSlideButton.IsEnabled = currentSlideNumber > 0 && currentSlideNumber < slides.SlideCount;
            }
        }
        return false;
    }

    private void ApplyZoom()
    {
        textPreview.FontSize = zoom.Value;
        markdownPreview.Zoom = Math.Clamp(zoom.Value / 15d * 100d, markdownPreview.MinZoom, markdownPreview.MaxZoom);
        pagePreview.Zoom = Math.Clamp(zoom.Value / 15d * 100d, 5d, 500d);
        foreach (var image in FindPdfPageImages())
            image.LayoutTransform = new ScaleTransform(zoom.Value / 15d, zoom.Value / 15d);
        tablePreview.CellFontSize = Math.Max(11, zoom.Value - 1);
        slideTitle.FontSize = Math.Max(24, zoom.Value + 15);
        slideTitle.LineHeight = slideTitle.FontSize * 1.3;
        slideBody.FontSize = Math.Max(16, zoom.Value + 5);
        slideBody.LineHeight = slideBody.FontSize * 1.55;
    }

    private async Task NavigateDocumentPageAsync(int pageNumber, bool debounce)
    {
        if (document is not IPagedPreviewDocument paged || loadCancellation is null) return;
        pageNavigationCancellation?.Cancel();
        pageNavigationCancellation?.Dispose();
        pageNavigationCancellation = CancellationTokenSource.CreateLinkedTokenSource(loadCancellation.Token);
        var cancellation = pageNavigationCancellation;
        try
        {
            if (debounce) await Task.Delay(140, cancellation.Token);
            status.Text = $"正在渲染第 {pageNumber:N0} / {paged.PageCount:N0} 页…";
            var timer = Stopwatch.StartNew();
            var page = await paged.ReadPageAsync(pageNumber, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            var bitmap = BitmapSource.Create(
                page.Width,
                page.Height,
                96,
                96,
                PixelFormats.Bgra32,
                null,
                page.Pixels,
                page.Stride);
            bitmap.Freeze();
            var existing = FindPdfPageBorder(page.PageNumber);
            if (existing is null)
            {
                pdfPagesPanel.Children.Clear();
                pdfLastLoadedPage = page.PageNumber - 1;
                existing = AddPdfPage(page.PageNumber, bitmap);
                pdfLastLoadedPage = page.PageNumber;
                await LoadNextPdfBatchAsync();
            }
            else if (existing.Child is Image image)
            {
                image.Source = bitmap;
            }
            existing.BringIntoView();
            timer.Stop();
            changingPageJump = true;
            pageJumpSlider.Value = page.PageNumber;
            pageJumpLabel.Text = $"{page.PageNumber:N0} / {paged.PageCount:N0}";
            changingPageJump = false;
            status.Text = $"PDF 第 {page.PageNumber:N0} / {paged.PageCount:N0} 页 · 渲染 {timer.ElapsedMilliseconds:N0} ms";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException)
        {
            status.Text = $"PDF 页面渲染失败：{exception.Message}";
        }
        finally
        {
            if (ReferenceEquals(pageNavigationCancellation, cancellation)) pageNavigationCancellation = null;
            cancellation.Dispose();
        }
    }

    private async Task LoadNextPdfBatchAsync()
    {
        if (pdfBatchLoading || document is not IPagedPreviewDocument paged || loadCancellation is null ||
            pdfLastLoadedPage >= paged.PageCount)
            return;

        var cancellation = loadCancellation.Token;
        pdfBatchLoading = true;
        try
        {
            var finalPage = Math.Min(paged.PageCount, pdfLastLoadedPage + PdfPageBatchSize);
            for (var pageNumber = pdfLastLoadedPage + 1; pageNumber <= finalPage; pageNumber++)
            {
                var page = await paged.ReadPageAsync(pageNumber, cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (!ReferenceEquals(paged, document)) return;
                var bitmap = BitmapSource.Create(page.Width, page.Height, 96, 96, PixelFormats.Bgra32,
                    null, page.Pixels, page.Stride);
                bitmap.Freeze();
                AddPdfPage(page.PageNumber, bitmap);
                pdfLastLoadedPage = page.PageNumber;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }
            status.Text = $"PDF 连续阅读 · 已载入 {pdfLastLoadedPage:N0} / {paged.PageCount:N0} 页 · 向下滚动继续加载";
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException)
        {
            status.Text = $"PDF 页面渲染失败：{exception.Message}";
        }
        finally { pdfBatchLoading = false; }
    }

    private async Task RefreshPdfViewportAsync()
    {
        if (document is not IPagedPreviewDocument paged || loadCancellation is null || pdfPageScroll.ActualHeight <= 0) return;
        if (pdfViewportLoading) { pdfViewportPending = true; return; }
        var token = loadCancellation.Token;
        pdfViewportLoading = true;
        try
        {
            foreach (var surface in pdfPagesPanel.Children.OfType<Border>().ToArray())
            {
                if (surface.Child is not Image image || surface.Tag is not int number) continue;
                if (!surface.IsLoaded) continue;
                var bounds = surface.TransformToAncestor(pdfPageScroll)
                    .TransformBounds(new Rect(0, 0, surface.ActualWidth, surface.ActualHeight));
                if (bounds.Bottom < -700 || bounds.Top > pdfPageScroll.ActualHeight + 700)
                {
                    image.Source = null; // Keep measured page dimensions, release the offscreen bitmap.
                    continue;
                }
                if (image.Source is not null) continue;
                var page = await paged.ReadPageAsync(number, token);
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(document, paged)) return;
                var bitmap = BitmapSource.Create(page.Width, page.Height, 96, 96, PixelFormats.Bgra32,
                    null, page.Pixels, page.Stride);
                bitmap.Freeze();
                image.Source = bitmap;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        { status.Text = "页面恢复失败：" + exception.Message; }
        finally { pdfViewportLoading = false; }
        if (pdfViewportPending)
        {
            pdfViewportPending = false;
            await RefreshPdfViewportAsync();
        }
    }

    private Border AddPdfPage(int pageNumber, BitmapSource bitmap)
    {
        var image = new Image
        {
            Source = bitmap,
            Width = bitmap.PixelWidth,
            Height = bitmap.PixelHeight,
            Stretch = Stretch.Fill,
            SnapsToDevicePixels = true,
            LayoutTransform = new ScaleTransform(zoom.Value / 15d, zoom.Value / 15d)
        };
        var surface = new Border
        {
            Tag = pageNumber,
            Margin = new Thickness(28, 18, 28, 18),
            Padding = new Thickness(1),
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(74, 80, 92)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = image
        };
        pdfPagesPanel.Children.Add(surface);
        return surface;
    }

    private Border? FindPdfPageBorder(int pageNumber) => pdfPagesPanel.Children
        .OfType<Border>()
        .FirstOrDefault(border => border.Tag is int value && value == pageNumber);

    private IEnumerable<Image> FindPdfPageImages() => pdfPagesPanel.Children
        .OfType<Border>()
        .Select(border => border.Child)
        .OfType<Image>();

    private async Task PlayEmbeddedVideoAsync(SlideVideoPreview video)
    {
        StopShow();
        if (document is not IEmbeddedVideoDocument media || loadCancellation is null) return;
        if (embeddedVideoLoading) return;
        embeddedVideoLoading = true;
        var token = loadCancellation.Token;
        var originalDocument = document;
        string? temporaryPath = null;
        try
        {
            CloseVideo();
            var data = await media.ReadVideoAsync(video.PartName, token);
            token.ThrowIfCancellationRequested();
            temporaryPath = Path.Combine(Path.GetTempPath(), $"ExusiAI-video-{Guid.NewGuid():N}{Path.GetExtension(video.PartName)}");
            await File.WriteAllBytesAsync(temporaryPath, data, token);
            token.ThrowIfCancellationRequested();
            await using var validated = await new VideoFileViewerProvider().OpenAsync(temporaryPath, ViewerOpenOptions.Default, token);
            token.ThrowIfCancellationRequested();
            embeddedVideoPath = temporaryPath;
            temporaryPath = null;
            slideScroll.Visibility = Visibility.Collapsed;
            videoPreview.Visibility = Visibility.Visible;
            videoPreview.Open(embeddedVideoPath, embedded: true);
        }
        catch (OperationCanceledException) { if (ReferenceEquals(originalDocument, document)) CloseVideo(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(originalDocument, document))
            {
                CloseVideo();
                status.Text = "内嵌视频无法打开：" + exception.Message;
            }
        }
        finally
        {
            embeddedVideoLoading = false;
            if (temporaryPath is not null)
            {
                try { File.Delete(temporaryPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private void CloseVideo()
    {
        videoPreview.Close();
        videoPreview.Visibility = Visibility.Collapsed;
        if (embeddedVideoPath is not null)
        {
            try { File.Delete(embeddedVideoPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            embeddedVideoPath = null;
        }
    }

    private void RenderSlide(SlidePreview slide)
    {
        if (embeddedVideoPath is not null)
        {
            CloseVideo();
            slideScroll.Visibility = Visibility.Visible;
        }
        slideVisualCanvas.Children.Clear();
        if (slide.Visual is { } visual && visual.Width > 0 && visual.Height > 0 &&
            (visual.Elements.Length > 0 || !visual.Images.IsDefaultOrEmpty || !visual.Videos.IsDefaultOrEmpty))
        {
            slideTitle.Visibility = Visibility.Collapsed;
            slideBody.Text = string.Empty;
            slideEmpty.Visibility = Visibility.Collapsed;
            slideVisualCanvas.Visibility = Visibility.Visible;
            var scaleX = slideVisualCanvas.Width / visual.Width;
            var scaleY = slideVisualCanvas.Height / visual.Height;
            foreach (var image in visual.Images.IsDefault ? ImmutableArray<SlideImagePreview>.Empty : visual.Images)
            {
                try
                {
                    using var stream = new MemoryStream(image.Data.ToArray(), writable: false);
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 1920;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    var crop = image.Crop ?? new SlideImageCrop(0, 0, 0, 0);
                    var brush = new ImageBrush(bitmap)
                    {
                        Stretch = Stretch.Fill,
                        ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                        Viewbox = new Rect(crop.Left, crop.Top,
                            1 - crop.Left - crop.Right, 1 - crop.Top - crop.Bottom),
                        TileMode = TileMode.None
                    };
                    brush.Freeze();
                    var transform = new TransformGroup();
                    transform.Children.Add(new ScaleTransform(image.FlipHorizontal ? -1 : 1,
                        image.FlipVertical ? -1 : 1));
                    transform.Children.Add(new RotateTransform(image.Rotation));
                    transform.Freeze();
                    var view = new System.Windows.Shapes.Rectangle
                    {
                        Fill = brush,
                        Width = Math.Max(1, image.Width * scaleX),
                        Height = Math.Max(1, image.Height * scaleY),
                        RenderTransformOrigin = new Point(0.5, 0.5),
                        RenderTransform = transform
                    };
                    Canvas.SetLeft(view, image.X * scaleX);
                    Canvas.SetTop(view, image.Y * scaleY);
                    Canvas.SetZIndex(view, image.ZIndex);
                    slideVisualCanvas.Children.Add(view);
                }
                catch (Exception exception) when (exception is IOException or NotSupportedException or FileFormatException)
                {
                    // A malformed image degrades to the remaining safe slide content.
                }
            }
            foreach (var video in visual.Videos.IsDefault ? ImmutableArray<SlideVideoPreview>.Empty : visual.Videos)
            {
                var button = CreateSecondaryButton("▶ 播放内嵌视频");
                button.Width = Math.Max(1, video.Width * scaleX);
                button.Height = Math.Max(1, video.Height * scaleY);
                button.Click += async (_, _) => await PlayEmbeddedVideoAsync(video);
                Canvas.SetLeft(button, video.X * scaleX);
                Canvas.SetTop(button, video.Y * scaleY);
                Canvas.SetZIndex(button, video.ZIndex);
                slideVisualCanvas.Children.Add(button);
            }
            foreach (var element in visual.Elements)
            {
                var box = CreateSlideShape(element, scaleX, scaleY);
                Canvas.SetLeft(box, element.X * scaleX);
                Canvas.SetTop(box, element.Y * scaleY);
                Canvas.SetZIndex(box, element.ZIndex);
                slideVisualCanvas.Children.Add(box);
            }
            return;
        }

        slideVisualCanvas.Visibility = Visibility.Collapsed;
        RenderSlideText(slide.Text);
    }

    private void AnimateSlideTransition(SlideTransitionPreview? transition)
    {
        if (slideScroll.Content is not FrameworkElement surface) return;
        surface.BeginAnimation(OpacityProperty, null);
        surface.Opacity = 1;
        surface.RenderTransform = Transform.Identity;
        if (transition is null || transition.Kind is SlideTransitionKind.None or SlideTransitionKind.Cut) return;

        var duration = new Duration(TimeSpan.FromMilliseconds(Math.Clamp(transition.DurationMilliseconds, 120, 1200)));

        switch (transition.Kind)
        {
            case SlideTransitionKind.Push:
            case SlideTransitionKind.Cover:
            case SlideTransitionKind.Uncover:
            case SlideTransitionKind.Wipe:
                var horizontal = transition.Direction is "l" or "r";
                var negative = transition.Direction is "l" or "u";
                var offset = (negative ? -1 : 1) * (horizontal ? 90 : 54);
                var translate = new TranslateTransform();
                surface.RenderTransform = translate;
                var movement = new DoubleAnimation(offset, 0, duration)
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                translate.BeginAnimation(horizontal ? TranslateTransform.XProperty : TranslateTransform.YProperty, movement);
                surface.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1, duration));
                break;

            case SlideTransitionKind.Split:
            case SlideTransitionKind.Shape:
            case SlideTransitionKind.Wheel:
            case SlideTransitionKind.Zoom:
                surface.RenderTransformOrigin = new Point(0.5, 0.5);
                var scale = new ScaleTransform(0.94, 0.94);
                surface.RenderTransform = scale;
                var scaling = new DoubleAnimation(0.94, 1, duration)
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaling);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaling);
                surface.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
                break;

            default:
                surface.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
                break;
        }
    }

    private static FrameworkElement CreateSlideShape(SlideElementPreview element, double scaleX, double scaleY)
    {
        var width = Math.Max(1, element.Width * scaleX);
        var height = Math.Max(1, element.Height * scaleY);
        var fill = ParseSlideBrush(element.FillColor, Brushes.Transparent);
        var stroke = ParseSlideBrush(element.StrokeColor, Brushes.Transparent);
        var strokeWidth = Math.Max(0, element.StrokeWidth * Math.Min(scaleX, scaleY));
        FrameworkElement visual;

        if (element.ShapeKind == SlideShapeKind.Line)
        {
            visual = new SlideLine
            {
                X1 = 0,
                Y1 = 0,
                X2 = width,
                Y2 = height,
                Width = width,
                Height = height,
                Stroke = element.StrokeColor is null ? ParseSlideBrush(element.FillColor, Brushes.Black) : stroke,
                StrokeThickness = Math.Max(1, strokeWidth),
                Stretch = Stretch.Fill
            };
        }
        else
        {
            var grid = new Grid { Width = width, Height = height };
            if (element.ShapeKind == SlideShapeKind.Ellipse)
            {
                grid.Children.Add(new SlideEllipse
                {
                    Fill = fill,
                    Stroke = stroke,
                    StrokeThickness = strokeWidth
                });
            }
            else
            {
                grid.Children.Add(new Border
                {
                    Background = fill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(strokeWidth),
                    CornerRadius = element.ShapeKind == SlideShapeKind.RoundedRectangle
                        ? new CornerRadius(Math.Min(width, height) * 0.12)
                        : default
                });
            }

            if (!string.IsNullOrEmpty(element.Text))
            {
                grid.Children.Add(new TextBlock
                {
                    Text = element.Text,
                    Margin = new Thickness(4),
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = ParseSlideBrush(element.TextColor, Brushes.Black),
                    FontSize = Math.Clamp(element.FontSize, 8, 72),
                    FontWeight = element.IsBold ? FontWeights.Bold : FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            visual = grid;
        }

        visual.RenderTransformOrigin = new Point(0.5, 0.5);
        visual.RenderTransform = new RotateTransform(element.Rotation);
        return visual;
    }

    private static Brush ParseSlideBrush(string? value, Brush fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        try { return (Brush)new BrushConverter().ConvertFromString(value)!; }
        catch (FormatException) { return fallback; }
        catch (NotSupportedException) { return fallback; }
    }

    private void RenderSlideText(string text)
    {
        var lines = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        slideTitle.Text = string.Empty;
        slideTitle.Visibility = Visibility.Collapsed;
        slideBody.Text = string.Empty;

        if (lines.Length == 0)
        {
            slideEmpty.Visibility = Visibility.Visible;
            return;
        }

        slideEmpty.Visibility = Visibility.Collapsed;
        if (lines[0].Length <= 90)
        {
            slideTitle.Text = lines[0];
            slideTitle.Visibility = Visibility.Visible;
            slideBody.Text = string.Join(Environment.NewLine + Environment.NewLine, lines.Skip(1));
        }
        else
        {
            slideBody.Text = string.Join(Environment.NewLine + Environment.NewLine, lines);
        }
    }

    private async Task LoadMoreSlideThumbnailsAsync()
    {
        if (document is not ISlidePreviewDocument slides || loadCancellation is null || operationCancellation is not null)
            return;

        var first = slideThumbnails.Count + 1;
        if (first > slides.SlideCount)
        {
            loadMoreSlidesButton.Visibility = Visibility.Collapsed;
            return;
        }

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(loadCancellation.Token);
        operationCancellation = operation;
        UpdateDocumentCommandState();
        loadMoreSlidesButton.IsEnabled = false;
        cancelButton.IsEnabled = true;
        try
        {
            var last = Math.Min(slides.SlideCount, first + SlideThumbnailBatchSize - 1);
            for (var number = first; number <= last; number++)
            {
                var slide = await slides.ReadSlideAsync(number, operation.Token);
                slideThumbnails.Add(new(number, CreateSlideThumbnailText(slide.Text)));
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }

            var current = slideThumbnails.FirstOrDefault(item => item.SlideNumber == currentSlideNumber);
            if (current is not null)
            {
                changingSlideThumbnailSelection = true;
                slideThumbnailList.SelectedItem = current;
                changingSlideThumbnailSelection = false;
            }
            status.Text = $"已载入 {slideThumbnails.Count:N0} / {slides.SlideCount:N0} 个幻灯片导航项";
        }
        catch (OperationCanceledException)
        {
            status.Text = "已取消加载幻灯片导航。";
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            status.Text = $"幻灯片导航加载失败：{exception.Message}";
        }
        finally
        {
            if (ReferenceEquals(operationCancellation, operation)) operationCancellation = null;
            cancelButton.IsEnabled = false;
            loadMoreSlidesButton.Visibility = slideThumbnails.Count < slides.SlideCount
                ? Visibility.Visible
                : Visibility.Collapsed;
            loadMoreSlidesButton.IsEnabled = slideThumbnails.Count < slides.SlideCount;
            UpdateDocumentCommandState();
        }
    }

    private static string CreateSlideThumbnailText(string text)
    {
        var compact = string.Join(
            " · ",
            text.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Take(2));
        if (compact.Length == 0) return "（无可提取文本）";
        return compact.Length <= 90 ? compact : compact[..87] + "…";
    }

    private async Task ExportCurrentDocumentAsync()
    {
        if (document is null || loadCancellation is null || operationCancellation is not null) return;
        if (isDirty)
        {
            var result = MessageBox.Show(
                "导出会读取磁盘中的完整文档。请先保存当前更改，再继续导出。",
                "保存后导出",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Information);
            if (result != MessageBoxResult.OK || !await SaveCurrentDocumentAsync()) return;
        }

        var tabular = document is ITabularPreviewDocument;
        var spreadsheet = document is IWorkbookPreviewDocument;
        var baseName = Path.GetFileNameWithoutExtension(document.Info.FilePath);
        var dialog = new SaveFileDialog
        {
            Title = "导出安全提取内容",
            FileName = baseName + "-export" + (tabular ? "" : ".txt"),
            Filter = spreadsheet
                ? "CSV 原始值（保留数值精度）|*.csv|CSV 显示值（与预览一致）|*.csv|TSV 原始值|*.tsv|TSV 显示值|*.tsv"
                : tabular ? "CSV 文件|*.csv|TSV 文件|*.tsv" : "纯文本|*.txt",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog() != true) return;

        if (tabular)
        {
            var expected = dialog.FilterIndex > (spreadsheet ? 2 : 1) ? ".tsv" : ".csv";
            if (!Path.GetExtension(dialog.FileName).Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                status.Text = $"文件类型和扩展名不一致，请使用 {expected} 后缀重新导出。";
                return;
            }
        }

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(loadCancellation.Token);
        operationCancellation = operation;
        UpdateDocumentCommandState();
        cancelButton.IsEnabled = true;
        status.Text = "正在流式导出安全提取内容…";
        try
        {
            if (document is IRichTextPreviewDocument)
            {
                await File.WriteAllTextAsync(dialog.FileName, textPreview.Text, new UTF8Encoding(false), operation.Token);
            }
            else
            {
                await using var exportDocument = await Providers.OpenAsync(
                    document.Info.FilePath,
                    spreadsheet ? ViewerOpenOptions.Default with { UseSpreadsheetDisplayValues = dialog.FilterIndex is 2 or 4 } : null,
                    cancellationToken: operation.Token);
                if (document is IWorkbookPreviewDocument currentWorkbook &&
                    exportDocument is IWorkbookPreviewDocument exportWorkbook)
                {
                    var sheet = currentWorkbook.WorksheetNames[currentWorkbook.ActiveWorksheetIndex];
                    var index = Array.IndexOf(exportWorkbook.WorksheetNames.ToArray(), sheet);
                    if (index < 0) throw new InvalidDataException("工作表已变化，请重新加载文件。");
                    exportWorkbook.SelectWorksheet(index);
                }

                await ViewerDocumentExporter.ExportAsync(exportDocument, dialog.FileName, operation.Token);
            }
            status.Text = $"导出完成 · {dialog.FileName}";
        }
        catch (OperationCanceledException)
        {
            status.Text = "已取消导出，临时文件已清理。";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or XmlException or NotSupportedException)
        {
            status.Text = $"导出失败：{exception.Message}";
            MessageBox.Show($"无法导出文档内容。\n\n{exception.Message}", "ExusiAI Viewer", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (ReferenceEquals(operationCancellation, operation)) operationCancellation = null;
            cancelButton.IsEnabled = false;
            UpdateDocumentCommandState();
        }
    }

    private void PrintCurrentView()
    {
        if (document is null) return;

        var content = pagePreviewMode
            ? textPreview.Text
            : markdownPreview.Visibility == Visibility.Visible && markdownParseResult is not null
            ? textPreview.Text[..Math.Min(textPreview.Text.Length, markdownParseResult.ParsedCharacters)]
            : textPreview.Visibility == Visibility.Visible
                ? textPreview.Text
                : tablePreview.Visibility == Visibility.Visible
                    ? tablePreview.PrintText(MaximumPrintCharacters)
                    : slideScroll.Visibility == Visibility.Visible
                        ? string.Join(Environment.NewLine + Environment.NewLine, new[] { slideTitle.Text, slideBody.Text }.Where(value => !string.IsNullOrWhiteSpace(value)))
                        : string.Empty;

        if (string.IsNullOrEmpty(content))
        {
            status.Text = "当前视图没有可打印的安全提取内容。";
            return;
        }
        if (content.Length > MaximumPrintCharacters)
        {
            status.Text = "当前视图超过 2 Mi 字符打印上限；请先缩小内容范围或使用流式导出。";
            return;
        }

        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;

        try
        {
            var flow = !richTextData.IsDefaultOrEmpty
                ? CreateRichTextFlowDocument()
                : markdownPreview.Visibility == Visibility.Visible && markdownParseResult is not null
                    ? CreateMarkdownFlowDocument(markdownParseResult, forPrint: true)
                    : new FlowDocument(new Paragraph(new Run(content)))
                {
                    FontFamily = textPreview.Visibility == Visibility.Visible
                        ? new FontFamily("Cascadia Mono, Consolas")
                        : new FontFamily("Segoe UI"),
                    FontSize = 12,
                    PagePadding = new Thickness(48),
                    ColumnWidth = double.PositiveInfinity
                };
            flow.PageWidth = dialog.PrintableAreaWidth;
            flow.PageHeight = dialog.PrintableAreaHeight;
            dialog.PrintDocument(((IDocumentPaginatorSource)flow).DocumentPaginator, document.Info.DisplayName);
            status.Text = "打印任务已提交；可在系统打印对话框中选择 Microsoft Print to PDF。";
        }
        catch (Exception exception) when (exception is System.Printing.PrintSystemException or InvalidOperationException)
        {
            status.Text = $"打印失败：{exception.Message}";
        }
    }

    private Task GoToLocationAsync()
    {
        if (document is not ITabularPreviewDocument)
        {
            GoToTextLine();
            return Task.CompletedTask;
        }
        if (TableCellAddress.TryParse(goToLineBox.Text, out var cell))
        {
            if (document is IWorkbookPreviewDocument && (cell.Row > 1_048_576 || cell.Column > 16_384))
            {
                status.Text = "工作表地址范围为 A1 至 XFD1048576。";
                return Task.CompletedTask;
            }
            searchCancellation?.Cancel();
            return NavigateTableCellAsync(cell, null);
        }
        status.Text = "请输入单元格地址，例如 B12 或 AA100。";
        return Task.CompletedTask;
    }

    private void GoToTextLine()
    {
        if (isMarkdownDocument && markdownPreviewMode) SetMarkdownPreviewMode(false);
        if (textPreview.Visibility != Visibility.Visible || !int.TryParse(goToLineBox.Text, out var requested)) return;

        var lineCount = TextDocumentStatistics.Calculate(textPreview.Text).Lines;
        if (lineCount <= 0) return;
        var target = Math.Clamp(requested, 1, lineCount);
        var index = TextDocumentStatistics.GetLineStart(textPreview.Text, target);
        textPreview.Select(index, 0);
        textPreview.ScrollToLine(textPreview.GetLineIndexFromCharacterIndex(index));
        textPreview.Focus();
        status.Text = requested == target
            ? $"已转到第 {target:N0} 行。"
            : $"输入超出范围，已转到最后一行（共 {lineCount:N0} 行）。";
    }

    private void ToggleMarkdownPreview()
    {
        if (!isMarkdownDocument) return;
        if (pagePreviewMode) SetPagePreviewMode(false);
        if (markdownPreviewMode)
        {
            SetMarkdownPreviewMode(false);
            status.Text = "Markdown 源码视图 · 可使用“启用编辑”修改内容";
            return;
        }

        textPreview.IsReadOnly = true;
        RenderMarkdownPreview();
        SetMarkdownPreviewMode(true);
        UpdateEditingUi();
        status.Text = markdownParseResult?.IsTruncated == true
            ? "Markdown 安全预览已达到 1 Mi 字符或 2,000 区块预算；源码仍完整保留。"
            : "Markdown 安全排版预览 · 不执行 HTML、脚本或外部资源";
    }

    private void SetMarkdownPreviewMode(bool enabled)
    {
        markdownPreviewMode = enabled && isMarkdownDocument;
        markdownPreview.Visibility = markdownPreviewMode ? Visibility.Visible : Visibility.Collapsed;
        textPreview.Visibility = markdownPreviewMode ? Visibility.Collapsed : Visibility.Visible;
        markdownPreviewButton.Content = markdownPreviewMode ? "查看源码" : "Markdown 预览";

        if (isMarkdownDocument)
        {
            slideNavigationPane.Visibility = markdownOutline.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            navigationPaneTitle.Text = "文档大纲";
            markdownOutlineList.Visibility = Visibility.Visible;
            slideThumbnailList.Visibility = Visibility.Collapsed;
            loadMoreSlidesButton.Visibility = Visibility.Collapsed;
        }
        if (document is not null) UpdateEditingUi();
    }

    private void TogglePagePreview()
    {
        if (document is not (ITextPreviewDocument or IRichTextPreviewDocument) || !textPreviewFullyLoaded) return;
        if (textPreview.Text.Length > MaximumPagePreviewCharacters)
        {
            status.Text = "文档超过首 20 页页面工作集；继续使用流式连续视图以避免课堂设备卡顿。";
            return;
        }
        SetPagePreviewMode(!pagePreviewMode);
        status.Text = pagePreviewMode
            ? $"页面视图 · {(landscapePages ? "横向" : "纵向")} · {(twoPageSpread ? "双页" : "单页")}"
            : "文本连续视图";
    }

    private void TogglePageOrientation()
    {
        if (!pagePreviewMode) return;
        landscapePages = !landscapePages;
        pageOrientationButton.Content = landscapePages ? "横向页面" : "纵向页面";
        RefreshPagePreview();
    }

    private void TogglePageSpread()
    {
        if (!pagePreviewMode) return;
        twoPageSpread = !twoPageSpread;
        pageSpreadButton.Content = twoPageSpread ? "双页" : "单页";
        ApplyPageSpread();
    }

    private void SetPagePreviewMode(bool enabled)
    {
        pagePreviewMode = enabled && document is (ITextPreviewDocument or IRichTextPreviewDocument) && textPreviewFullyLoaded;
        if (pagePreviewMode)
        {
            markdownPreviewMode = false;
            markdownPreview.Visibility = Visibility.Collapsed;
            textPreview.Visibility = Visibility.Collapsed;
            RefreshPagePreview();
        }
        else
        {
            pagePreview.Visibility = Visibility.Collapsed;
            pagePreview.Document = null;
            textPreview.Visibility = markdownPreviewMode ? Visibility.Collapsed : Visibility.Visible;
            markdownPreview.Visibility = markdownPreviewMode ? Visibility.Visible : Visibility.Collapsed;
        }

        pageViewButton.Content = pagePreviewMode ? "连续视图" : "页面视图";
        pageOrientationButton.Visibility = pagePreviewMode ? Visibility.Visible : Visibility.Collapsed;
        pageSpreadButton.Visibility = pagePreviewMode ? Visibility.Visible : Visibility.Collapsed;
        pageJumpSlider.Visibility = pagePreviewMode ? Visibility.Visible : Visibility.Collapsed;
        pageJumpLabel.Visibility = pagePreviewMode ? Visibility.Visible : Visibility.Collapsed;
        if (document is not null) UpdateEditingUi();
    }

    private void RefreshPagePreview()
    {
        if (!pagePreviewMode) return;
        var flow = !richTextData.IsDefaultOrEmpty
            ? CreateRichTextFlowDocument()
            : isMarkdownDocument && markdownParseResult is not null
                ? CreateMarkdownFlowDocument(markdownParseResult, forPrint: true)
                : new FlowDocument(new Paragraph(new Run(textPreview.Text)))
            {
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 12,
                PagePadding = new Thickness(64, 58, 64, 64),
                ColumnWidth = double.PositiveInfinity
            };

        const double portraitWidth = 793.7;
        const double portraitHeight = 1122.5;
        flow.PageWidth = landscapePages ? portraitHeight : portraitWidth;
        flow.PageHeight = landscapePages ? portraitWidth : portraitHeight;
        flow.ColumnWidth = double.PositiveInfinity;
        flow.Background = Brushes.White;
        flow.Foreground = Brushes.Black;
        pagePreview.Document = flow;
        pagePreview.Visibility = Visibility.Visible;
        ApplyPageSpread();
        ApplyZoom();
        Dispatcher.BeginInvoke(() =>
        {
            if (!pagePreviewMode || pagePreview.Document is null) return;
            var paginator = ((IDocumentPaginatorSource)flow).DocumentPaginator;
            paginator.ComputePageCount();
            changingPageJump = true;
            pageJumpSlider.Maximum = Math.Max(1, paginator.PageCount);
            pageJumpSlider.Value = 1;
            pageJumpLabel.Text = $"1 / {paginator.PageCount:N0}";
            changingPageJump = false;
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private FlowDocument CreateRichTextFlowDocument()
    {
        var flow = new FlowDocument
        {
            PagePadding = new Thickness(64, 58, 64, 64),
            ColumnWidth = double.PositiveInfinity
        };
        try
        {
            using var stream = new MemoryStream(richTextData.ToArray(), writable: false);
            new TextRange(flow.ContentStart, flow.ContentEnd).Load(stream, DataFormats.Rtf);
            return flow;
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("RTF formatting is malformed or unsupported.", exception);
        }
    }

    private void ApplyPageSpread()
    {
        if (!pagePreviewMode || pagePreview.Document is null) return;
        pagePreview.FitToMaxPagesAcross(twoPageSpread ? 2 : 1);
    }

    private void RenderMarkdownPreview()
    {
        markdownParseResult = SafeMarkdownParser.Parse(textPreview.Text);
        markdownOutline.Clear();
        markdownBlocksByLine.Clear();
        var flow = CreateMarkdownFlowDocument(markdownParseResult, forPrint: false);
        markdownPreview.Document = flow;
    }

    private FlowDocument CreateMarkdownFlowDocument(MarkdownParseResult result, bool forPrint)
    {
        var flow = new FlowDocument
        {
            PagePadding = forPrint ? new Thickness(48) : new Thickness(44, 32, 54, 48),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 15,
            LineHeight = 24,
            ColumnWidth = double.PositiveInfinity
        };
        if (!forPrint) flow.SetResourceReference(TextElement.ForegroundProperty, "TextPrimaryBrush");

        foreach (var source in result.Blocks)
        {
            Block block;
            switch (source.Kind)
            {
                case MarkdownBlockKind.Heading:
                    var heading = new Paragraph
                    {
                        FontSize = source.Level switch { 1 => 30, 2 => 24, 3 => 20, _ => 17 },
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(0, source.Level <= 2 ? 22 : 14, 0, 8),
                        KeepWithNext = true
                    };
                    AddMarkdownInlines(heading, source.Text);
                    block = heading;
                    if (!forPrint)
                    {
                        markdownOutline.Add(new(source.SourceLine, source.Level, source.Text));
                        markdownBlocksByLine[source.SourceLine] = block;
                    }
                    break;
                case MarkdownBlockKind.UnorderedListItem:
                case MarkdownBlockKind.OrderedListItem:
                    var prefix = source.Kind == MarkdownBlockKind.OrderedListItem ? $"{source.Level}.  " : "•  ";
                    var listItem = new Paragraph { Margin = new Thickness(22, 2, 0, 4) };
                    listItem.Inlines.Add(new Run(prefix) { FontWeight = FontWeights.SemiBold });
                    AddMarkdownInlines(listItem, source.Text);
                    block = listItem;
                    break;
                case MarkdownBlockKind.Quote:
                    var quote = new Paragraph
                    {
                        FontStyle = FontStyles.Italic,
                        Padding = new Thickness(14, 8, 12, 8),
                        Margin = new Thickness(0, 8, 0, 10),
                        BorderThickness = new Thickness(3, 0, 0, 0)
                    };
                    if (!forPrint) quote.SetResourceReference(Block.BorderBrushProperty, "AccentBrush");
                    AddMarkdownInlines(quote, source.Text);
                    block = quote;
                    break;
                case MarkdownBlockKind.Code:
                    var code = new Paragraph(new Run(source.Text))
                    {
                        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                        FontSize = 13,
                        LineHeight = 20,
                        Padding = new Thickness(14),
                        Margin = new Thickness(0, 8, 0, 12),
                        TextAlignment = TextAlignment.Left
                    };
                    if (!forPrint) code.SetResourceReference(TextElement.BackgroundProperty, "SurfaceAltBrush");
                    block = code;
                    break;
                case MarkdownBlockKind.Rule:
                    var rule = new BlockUIContainer(new Border { Height = 1, Margin = new Thickness(0, 12, 0, 12) });
                    if (rule.Child is Border border && !forPrint)
                        border.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
                    block = rule;
                    break;
                default:
                    var paragraph = new Paragraph { Margin = new Thickness(0, 3, 0, 9) };
                    AddMarkdownInlines(paragraph, source.Text);
                    block = paragraph;
                    break;
            }
            flow.Blocks.Add(block);
        }

        if (result.IsTruncated)
        {
            flow.Blocks.Add(new Paragraph(new Run("预览已达到安全预算；请切换源码视图查看其余内容。"))
            {
                FontStyle = FontStyles.Italic,
                Margin = new Thickness(0, 24, 0, 0)
            });
        }
        return flow;
    }

    private static void AddMarkdownInlines(Paragraph paragraph, string text)
    {
        foreach (var item in SafeMarkdownParser.ParseInlines(text))
        {
            var run = new Run(item.Text);
            switch (item.Kind)
            {
                case MarkdownInlineKind.Bold:
                    run.FontWeight = FontWeights.Bold;
                    break;
                case MarkdownInlineKind.Italic:
                    run.FontStyle = FontStyles.Italic;
                    break;
                case MarkdownInlineKind.Code:
                    run.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                    break;
            }
            paragraph.Inlines.Add(run);
        }
    }

    private void NavigateMarkdownHeading(MarkdownOutlineOption option)
    {
        if (markdownPreviewMode && markdownBlocksByLine.TryGetValue(option.SourceLine, out var block))
        {
            block.BringIntoView();
            status.Text = $"大纲 · 第 {option.SourceLine:N0} 行 · {option.Title}";
            return;
        }

        SetMarkdownPreviewMode(false);
        goToLineBox.Text = option.SourceLine.ToString(CultureInfo.CurrentCulture);
        GoToTextLine();
    }

    private void InvalidateSearch()
    {
        if (searchCancellation is null && searchResults.Count == 0) return;
        searchGeneration++;
        searchCancellation?.Cancel();
        searchResults.Clear();
        searchPane.Visibility = Visibility.Collapsed;
        cancelButton.IsEnabled = operationCancellation is not null || tableJump is not null;
        UpdateDocumentCommandState();
    }

    private async Task SearchCurrentDocumentAsync(bool previous = false)
    {
        if (document is null || loadCancellation is null || string.IsNullOrWhiteSpace(searchBox.Text)) return;

        var query = searchBox.Text.Trim();
        if (query.Length > 512) { status.Text = "搜索词最多 512 个字符。"; return; }
        var options = new ViewerSearchOptions(matchCase.IsChecked == true, wholeCell.IsChecked == true);
        var generation = ++searchGeneration;
        tableJump?.Cancel();
        searchCancellation?.Cancel();
        using var search = CancellationTokenSource.CreateLinkedTokenSource(loadCancellation.Token);
        searchCancellation = search;
        var token = search.Token;
        searchResults.Clear();
        searchPane.Visibility = Visibility.Collapsed;
        documentInfoPane.Visibility = Visibility.Collapsed;
        cancelButton.IsEnabled = true;

        var timer = Stopwatch.StartNew();
        try
        {
            if (document is (IEditableTextDocument or IRichTextPreviewDocument) && textPreviewFullyLoaded)
            {
                SearchLoadedText(query, options);
            }
            else
            {
                await using var source = await Providers.OpenAsync(document.Info.FilePath, cancellationToken: token);
                if (generation != searchGeneration) return;
                if (document is IWorkbookPreviewDocument current && source is IWorkbookPreviewDocument workbook)
                {
                    var name = current.WorksheetNames[current.ActiveWorksheetIndex];
                    var index = Array.IndexOf(workbook.WorksheetNames.ToArray(), name);
                    if (index < 0) throw new InvalidDataException("工作表已变化，请重新加载文件。");
                    workbook.SelectWorksheet(index);
                }

                var hits = await ViewerSearchService.SearchWithOptionsAsync(source, query, options, 51, token);
                if (generation != searchGeneration) return;
                token.ThrowIfCancellationRequested();
                foreach (var hit in hits) searchResults.Add(new(hit));
            }
            if (generation != searchGeneration) return;
            var truncated = searchResults.Count > 50;
            if (truncated) searchResults.RemoveAt(50);
            resultsTitle.Text = truncated ? "搜索结果 · 仅显示前 50 项" : $"搜索结果 · {searchResults.Count} 项";
            searchPane.Visibility = searchResults.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            status.Text = $"搜索 {timer.ElapsedMilliseconds:N0} ms · " + (searchResults.Count == 0 ? "未找到匹配项" : resultsTitle.Text);
            if (searchResults.Count > 0)
            {
                searchResultList.SelectedIndex = previous ? searchResults.Count - 1 : 0;
                searchResultList.ScrollIntoView(searchResultList.SelectedItem);
            }
        }
        catch (OperationCanceledException)
        {
            if (generation == searchGeneration) status.Text = "已取消搜索。";
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or XmlException or UnauthorizedAccessException or ArgumentException)
        {
            if (generation == searchGeneration) status.Text = $"搜索被安全终止：{exception.Message}";
        }
        finally
        {
            if (ReferenceEquals(searchCancellation, search)) searchCancellation = null;
            if (generation == searchGeneration) cancelButton.IsEnabled = operationCancellation is not null || tableJump is not null;
            UpdateDocumentCommandState();
        }
    }

    private async Task NavigateSearchSelectionAsync(int direction)
    {
        if (searchResults.Count == 0)
        {
            await SearchCurrentDocumentAsync(previous: direction < 0);
            return;
        }

        var current = searchResultList.SelectedIndex;
        var next = current < 0
            ? direction < 0 ? searchResults.Count - 1 : 0
            : (current + direction + searchResults.Count) % searchResults.Count;
        searchResultList.SelectedIndex = next;
        searchResultList.ScrollIntoView(searchResultList.SelectedItem);
        searchPane.Visibility = Visibility.Visible;
        status.Text = $"搜索结果 {next + 1:N0} / {searchResults.Count:N0}";
    }

    private void CleanLines(bool distinct) => TransformLines(input => LineCleanup.Apply(input, distinct));

    private void TransformLines(Func<string, string> transform)
    {
        if (document is not IEditableTextDocument || !textPreviewFullyLoaded ||
            textPreview.IsReadOnly || markdownPreviewMode || pagePreviewMode) return;
        var all = textPreview.SelectionLength == 0;
        var start = all ? 0 : textPreview.SelectionStart;
        var input = all ? textPreview.Text : textPreview.SelectedText;
        var result = transform(input);
        if (result == input) { status.Text = "文本行没有变化"; return; }
        textPreview.Focus();
        using (textPreview.DeclareChangeBlock())
        {
            textPreview.Select(start, input.Length);
            textPreview.SelectedText = result;
        }
        textPreview.Select(start, all ? 0 : result.Length);
        status.Text = "已整理文本行，可按 Ctrl+Z 撤销";
    }

    private void ToggleTextWrapping()
    {
        textPreview.TextWrapping = textPreview.TextWrapping == TextWrapping.NoWrap
            ? TextWrapping.Wrap
            : TextWrapping.NoWrap;
        textPreview.HorizontalScrollBarVisibility = textPreview.TextWrapping == TextWrapping.Wrap
            ? ScrollBarVisibility.Disabled
            : ScrollBarVisibility.Auto;
        wrapTextButton.Content = textPreview.TextWrapping == TextWrapping.Wrap ? "取消换行" : "自动换行";
        status.Text = textPreview.TextWrapping == TextWrapping.Wrap ? "已启用自动换行。" : "已关闭自动换行。";
    }

    private void ScheduleTextStatistics()
    {
        if (textPreview.Visibility != Visibility.Visible && !isMarkdownDocument) return;
        statisticsTimer.Stop();
        statisticsTimer.Start();
    }

    private void UpdateTextStatistics()
    {
        if (textPreview.Visibility != Visibility.Visible && !isMarkdownDocument) return;

        var statistics = TextDocumentStatistics.Calculate(textPreview.Text);
        var caret = Math.Clamp(textPreview.CaretIndex, 0, textPreview.Text.Length);
        var position = TextDocumentStatistics.Locate(textPreview.Text, caret);
        textStatistics.Text = $"{statistics.Lines:N0} 行 · {statistics.Words:N0} 词 · {statistics.Characters:N0} 字符 · 第 {position.Line:N0} 行，第 {position.Column:N0} 列";
        textStatistics.Visibility = Visibility.Visible;
    }

    private async Task ReloadCurrentDocumentAsync()
    {
        if (document is null) return;
        if (!await ResolvePendingChangesAsync()) return;

        var path = document.Info.FilePath;
        if (!File.Exists(path))
        {
            status.Text = "源文件已被移动或删除，无法重新加载。";
            return;
        }

        await OpenAsync(path, skipPendingPrompt: true);
        status.Text = "已从磁盘重新加载。";
    }

    private void ToggleDocumentInfo()
    {
        if (document is null) return;
        if (documentInfoPane.Visibility == Visibility.Visible)
        {
            documentInfoPane.Visibility = Visibility.Collapsed;
            return;
        }

        searchPane.Visibility = Visibility.Collapsed;
        BuildDocumentInfo();
        documentInfoPane.Visibility = Visibility.Visible;
    }

    private void BuildDocumentInfo()
    {
        documentInfoContent.Children.Clear();
        if (document is null) return;

        documentInfoContent.Children.Add(new TextBlock
        {
            Text = "文档信息",
            FontSize = 19,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 16)
        });

        var file = new FileInfo(document.Info.FilePath);
        AddInfoRow("名称", document.Info.DisplayName);
        AddInfoRow("类型", document.Info.FormatName);
        AddInfoRow("大小", FormatBytes(document.Info.Length));
        AddInfoRow("修改时间", file.Exists ? file.LastWriteTime.ToString("g", CultureInfo.CurrentCulture) : "文件已不存在");
        AddInfoRow("模式", document is IEditableTextDocument && textPreviewFullyLoaded ? "可编辑文本" : "安全只读");
        AddInfoRow("路径", document.Info.FilePath);

        if (!document.Info.Warnings.IsDefaultOrEmpty)
        {
            documentInfoContent.Children.Add(new TextBlock
            {
                Text = "安全与兼容性",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 18, 0, 8)
            });
            foreach (var warning in document.Info.Warnings)
            {
                documentInfoContent.Children.Add(new TextBlock
                {
                    Text = "• " + warning,
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.76,
                    Margin = new Thickness(0, 0, 0, 7)
                });
            }
        }

        void AddInfoRow(string label, string value)
        {
            documentInfoContent.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                Opacity = 0.62,
                Margin = new Thickness(0, 0, 0, 2)
            });
            documentInfoContent.Children.Add(new TextBlock
            {
                Text = value,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
        }
    }

    private void OpenCurrentFileLocation()
    {
        if (document is null) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{document.Info.FilePath}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            status.Text = $"无法打开文件位置：{exception.Message}";
        }
    }

    private void CopyCurrentFilePath()
    {
        if (document is null) return;
        try
        {
            Clipboard.SetText(document.Info.FilePath);
            status.Text = "已复制完整路径。";
        }
        catch (System.Runtime.InteropServices.ExternalException exception)
        {
            status.Text = $"复制路径失败：{exception.Message}";
        }
    }

    private async Task ClearRecentFilesAsync()
    {
        await recentFilesStore.ClearAsync();
        await RefreshRecentFilesAsync();
        await RefreshWelcomeAsync();
        status.Text = "已清除最近使用记录；不会删除任何文档。";
    }

    private void UpdateDocumentCommandState()
    {
        var hasDocument = document is not null;
        if (document is StreamingCsvDocument or IWorkbookPreviewDocument) editButton.IsEnabled = operationCancellation is null;
        reloadButton.IsEnabled = hasDocument && operationCancellation is null;
        documentInfoButton.IsEnabled = hasDocument;
        openFolderButton.IsEnabled = hasDocument;
        copyPathButton.IsEnabled = hasDocument;
        wrapTextButton.IsEnabled = document is ITextPreviewDocument;
        previousSearchButton.IsEnabled = searchResults.Count > 0;
        nextSearchButton.IsEnabled = searchResults.Count > 0;
        exportButton.IsEnabled = document is ITextPreviewDocument or ITabularPreviewDocument or ISlidePreviewDocument && operationCancellation is null;
        printButton.IsEnabled = hasDocument && document is not IPagedPreviewDocument and not ILocalVideoDocument && operationCancellation is null;
        wholeCell.Visibility = document is ITabularPreviewDocument ? Visibility.Visible : Visibility.Collapsed;
        var canJump = CanGoToLocation;
        goToLineBox.IsEnabled = goToLineButton.IsEnabled = canJump;
        goToLineBox.Visibility = goToLineButton.Visibility = canJump ? Visibility.Visible : Visibility.Collapsed;
        goToLineButton.Content = document is ITabularPreviewDocument ? "定位单元格" : "转到行";
        goToLineBox.ToolTip = document is ITabularPreviewDocument ? "输入单元格地址，例如 B12（Ctrl+G）" : "输入文本行号并按 Enter";
        markdownPreviewButton.IsEnabled = isMarkdownDocument;
        markdownPreviewButton.Visibility = isMarkdownDocument ? Visibility.Visible : Visibility.Collapsed;
        loadMoreSlidesButton.IsEnabled = operationCancellation is null &&
                                         document is ISlidePreviewDocument slides &&
                                         slideThumbnails.Count < slides.SlideCount;
    }

    private void StartWatchingCurrentFile()
    {
        fileWatcher?.Dispose();
        fileWatcher = null;
        if (document is null) return;

        var directory = Path.GetDirectoryName(document.Info.FilePath);
        var fileName = Path.GetFileName(document.Info.FilePath);
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(fileName)) return;

        try
        {
            fileWatcher = new FileSystemWatcher(directory, fileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true
            };
            fileWatcher.Changed += CurrentFile_OnDiskChanged;
            fileWatcher.Deleted += CurrentFile_OnDiskChanged;
            fileWatcher.Renamed += CurrentFile_OnDiskChanged;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or PlatformNotSupportedException)
        {
            fileWatcher?.Dispose();
            fileWatcher = null;
        }
    }

    private void CurrentFile_OnDiskChanged(object sender, FileSystemEventArgs e)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (document is null) return;
            var currentWriteTime = File.Exists(document.Info.FilePath)
                ? File.GetLastWriteTimeUtc(document.Info.FilePath)
                : DateTime.MinValue;
            if (currentWriteTime == lastKnownWriteTimeUtc) return;

            externalChangePending = true;
            reloadButton.SetResourceReference(Button.BackgroundProperty, "AccentSoftBrush");
            status.Text = isDirty
                ? "磁盘上的文件已更改；当前编辑尚未保存，请保存或重新加载后处理冲突。"
                : "磁盘上的文件已更改，点击“重新加载”获取最新内容。";
        });
    }

    private void SearchLoadedText(string query, ViewerSearchOptions options)
    {
        var source = textPreview.Text;
        var searchFrom = 0;
        while (searchResults.Count < 51 && searchFrom <= source.Length - query.Length)
        {
            var index = source.IndexOf(query, searchFrom, options.Comparison);
            if (index < 0) break;

            searchResults.Add(new(new(
                ViewerSearchLocationKind.Text,
                index,
                0,
                CreateSearchSnippet(source, index, query.Length))));
            searchFrom = index + Math.Max(1, query.Length);
        }
    }

    private static string CreateSearchSnippet(string text, int matchIndex, int matchLength)
    {
        const int context = 28;
        var start = Math.Max(0, matchIndex - context);
        var end = Math.Min(text.Length, matchIndex + matchLength + context);
        var snippet = text[start..end]
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\t", " ", StringComparison.Ordinal)
            .Trim();
        if (start > 0) snippet = "…" + snippet;
        if (end < text.Length) snippet += "…";
        return snippet;
    }

    private async Task NavigateSearchResultAsync(ViewerSearchHit hit)
    {
        switch (hit.Kind)
        {
            case ViewerSearchLocationKind.Page:
                await NavigateDocumentPageAsync((int)hit.PrimaryIndex, debounce: false);
                break;

            case ViewerSearchLocationKind.Slide:
                await NavigateSlideAsync(checked((int)hit.PrimaryIndex));
                break;

            case ViewerSearchLocationKind.Text:
                if (pagePreviewMode) SetPagePreviewMode(false);
                if (isMarkdownDocument && markdownPreviewMode) SetMarkdownPreviewMode(false);
                if (textPreview.Visibility != Visibility.Visible) return;
                var index = checked((int)Math.Min(hit.PrimaryIndex, int.MaxValue));
                if (index < textPreview.Text.Length)
                {
                    var length = Math.Min(searchBox.Text.Trim().Length, textPreview.Text.Length - index);
                    textPreview.Select(index, length);
                    textPreview.Focus();
                    textPreview.ScrollToLine(textPreview.GetLineIndexFromCharacterIndex(index));
                }
                else
                {
                    status.Text = "该结果位于当前 8 MiB 界面缓存之外。";
                }
                break;

            case ViewerSearchLocationKind.Row:
                await NavigateTableCellAsync(new(hit.PrimaryIndex, hit.SecondaryIndex), searchGeneration);
                break;
        }
    }

    private async Task NavigateTableCellAsync(TableCellAddress cell, int? search)
    {
        var generation = ++tableJumpGeneration;
        tableJump?.Cancel();
        try
        {
            await WithTableReaderAsync(() => generation == tableJumpGeneration
                ? LocateCellAsync(cell, search) : Task.CompletedTask, search);
        }
        catch (OperationCanceledException)
        {
            if (generation == tableJumpGeneration) status.Text = "已取消定位。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or XmlException)
        {
            status.Text = $"无法定位单元格：{error.Message}";
        }
    }

    private async Task LocateCellAsync(TableCellAddress cell, int? search)
    {
        if (document is not ITabularPreviewDocument || loadCancellation is null) return;
        if (tablePreview.SelectCell(cell))
        {
            status.Text = $"已定位到 {cell}";
            return;
        }

        var sheet = document is IWorkbookPreviewDocument workbook
            ? workbook.WorksheetNames[workbook.ActiveWorksheetIndex] : null;
        var owner = loadCancellation.Token;
        using var jump = new CancellationTokenSource();
        tableJump = jump;
        cancelButton.IsEnabled = true;
        var candidate = ReadForJumpAsync(document.Info.FilePath, sheet, cell, jump.Token, owner).GetAsyncEnumerator();
        var adopted = false;
        try
        {
            status.Text = $"正在定位 {cell}…";
            var found = await Task.Run(async () => await candidate.MoveNextAsync());
            owner.ThrowIfCancellationRequested();
            jump.Token.ThrowIfCancellationRequested();
            if (search.HasValue && search != searchGeneration) return;
            if (!found)
            {
                status.Text = $"未找到 {cell}，保留当前视图。";
                return;
            }
            // Once committed, cancellation of another jump must not invalidate this reader.
            tableJump = null;
            if (tablePages is not null) await tablePages.DisposeAsync();
            tablePages = candidate;
            adopted = true;
            var page = candidate.Current;
            tablePreview.Clear();
            tablePreview.Append(page);
            tablePreview.SelectCell(cell);
            status.Text = $"已定位到 {cell}";
            loadMoreButton.Visibility = page.IsFinal ? Visibility.Collapsed : Visibility.Visible;
            loadMoreButton.IsEnabled = !page.IsFinal;
        }
        finally
        {
            tableJump = null;
            cancelButton.IsEnabled = operationCancellation is not null || searchCancellation is not null;
            if (!adopted) await candidate.DisposeAsync();
        }
    }

    private async IAsyncEnumerable<TabularPage> ReadForJumpAsync(string path, string? sheet,
        TableCellAddress cell, CancellationToken jump, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken owner)
    {
        // Keep the document cancellation link alive for all subsequent "load more" calls.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(owner, jump);
        await foreach (var page in TableNavigation.ReadFromCellAsync(Providers, path, sheet, cell,
                           cancellationToken: linked.Token).ConfigureAwait(false))
            yield return page;
    }

    private async Task PrewarmAdjacentSlidesAsync(
        ISlidePreviewDocument slides,
        int slideNumber,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (var neighbor in new[] { slideNumber - 1, slideNumber + 1 }
                         .Where(number => number >= 1 && number <= slides.SlideCount)
                         .Distinct())
            {
                cancellationToken.ThrowIfCancellationRequested();
                _ = await slides.ReadSlideAsync(neighbor, cancellationToken);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (InvalidDataException) { }
    }

    private async Task EditSourceTableAsync()
    {
        if (document is not (StreamingCsvDocument or IWorkbookPreviewDocument) || loadCancellation is null ||
            operationCancellation is not null || shuttingDown) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(loadCancellation.Token);
        operationCancellation = operation;
        cancelButton.IsEnabled = true;
        UpdateDocumentCommandState();
        status.Text = "正在按原始顺序读取完整表格…";
        var source = document;
        string? reopen = null;
        try
        {
            if (source is IWorkbookPreviewDocument workbook)
            {
                var sheet = workbook.WorksheetNames[workbook.ActiveWorksheetIndex];
                var edits = await Task.Run(() => new WorkbookEdits(source.Info.FilePath, operation.Token));
                if (operation.IsCancellationRequested || shuttingDown || document != source) return;
                cancelButton.IsEnabled = false;
                var window = new WorkbookEditorWindow(edits, sheet) { Owner = Window.GetWindow(this) };
                window.ShowDialog();
                reopen = window.SavedPath;
                status.Text = "已返回工作簿预览。";
            }
            else
            {
                var model = await Task.Run(() => TableEditSession.OpenAsync(source.Info.FilePath, operation.Token));
                if (operation.IsCancellationRequested || shuttingDown || document != source) return;
                cancelButton.IsEnabled = false;
                var editor = new TableEditorWindow(model) { Owner = Window.GetWindow(this) };
                editor.ShowDialog();
                if (editor.WroteFile) reopen = model.FilePath;
                else status.Text = "已返回表格预览。";
            }
        }
        catch (OperationCanceledException) { status.Text = "已取消读取。"; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            status.Text = $"无法编辑表格：{ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(operationCancellation, operation)) operationCancellation = null;
            cancelButton.IsEnabled = tableJump is not null || searchCancellation is not null;
            UpdateDocumentCommandState();
        }
        if (reopen is not null && !shuttingDown && document == source) await OpenAsync(reopen);
    }

    private void ToggleTextEditing()
    {
        if (document is not IEditableTextDocument || !textPreviewFullyLoaded)
            return;

        if (pagePreviewMode) SetPagePreviewMode(false);

        if (isMarkdownDocument && markdownPreviewMode)
        {
            SetMarkdownPreviewMode(false);
            textPreview.IsReadOnly = false;
        }
        else
        {
            textPreview.IsReadOnly = !textPreview.IsReadOnly;
            if (isMarkdownDocument && textPreview.IsReadOnly)
            {
                RenderMarkdownPreview();
                SetMarkdownPreviewMode(true);
            }
        }
        UpdateEditingUi();
        if (!textPreview.IsReadOnly)
        {
            textPreview.Focus();
            status.Text = "编辑模式 · Ctrl+S 保存 · Ctrl+Z/Ctrl+Y 撤销与重做";
        }
        else
        {
            status.Text = isDirty
                ? "已退出编辑模式 · Markdown 预览已刷新 · 仍有未保存更改"
                : "已退出编辑模式";
        }
    }

    private void UpdateEditingUi()
    {
        var editable = document is IEditableTextDocument && textPreviewFullyLoaded;
        foreach (var button in new[]
                 {
                     saveButton, saveAsButton, editButton, undoButton, redoButton,
                     cutButton, copyButton, pasteButton, selectAllButton
                 })
        {
            button.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
        }

        saveButton.IsEnabled = editable && isDirty;
        saveAsButton.IsEnabled = editable;
        editButton.IsEnabled = editable;
        editButton.Content = markdownPreviewMode || pagePreviewMode || textPreview.IsReadOnly ? "启用编辑" : "结束编辑";

        var editing = editable && !textPreview.IsReadOnly && !markdownPreviewMode && !pagePreviewMode;
        undoButton.IsEnabled = editing;
        replaceTextButton.IsEnabled = sortLines.IsEnabled = uniqueLines.IsEnabled = removeBlankLines.IsEnabled = editing;
        redoButton.IsEnabled = editing;
        cutButton.IsEnabled = editing;
        pasteButton.IsEnabled = editing;
        copyButton.IsEnabled = editable && !markdownPreviewMode && !pagePreviewMode;
        selectAllButton.IsEnabled = editable && !markdownPreviewMode && !pagePreviewMode;

        modeChipText.Text = editable
            ? isDirty ? "已修改" : editing ? "编辑中" : markdownPreviewMode || pagePreviewMode ? "预览" : "可编辑"
            : "只读";

        if (document is StreamingCsvDocument or IWorkbookPreviewDocument)
        {
            editButton.Visibility = Visibility.Visible;
            editButton.IsEnabled = operationCancellation is null;
            editButton.Content = "编辑原表";
            modeChipText.Text = "表格预览";
        }

        if (document is not null)
            title.Text = document.Info.DisplayName + (isDirty ? " *" : string.Empty);
    }

    private async Task<bool> SaveCurrentDocumentAsync()
    {
        if (document is not IEditableTextDocument editable || !textPreviewFullyLoaded)
            return false;

        if (externalChangePending)
        {
            var overwrite = MessageBox.Show(
                "磁盘上的文件已被其他程序修改。继续保存会覆盖外部更改。是否仍要保存？",
                "检测到外部更改",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (overwrite != MessageBoxResult.Yes) return false;
        }

        try
        {
            await editable.SaveTextAsync(textPreview.Text, document.Info.FilePath);
            lastKnownWriteTimeUtc = File.GetLastWriteTimeUtc(document.Info.FilePath);
            externalChangePending = false;
            reloadButton.SetResourceReference(Button.BackgroundProperty, "SurfaceAltBrush");
            isDirty = false;
            UpdateEditingUi();
            status.Text = $"已保存 · {DateTime.Now:T}";
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            status.Text = $"保存失败：{exception.Message}";
            MessageBox.Show(
                $"无法保存文档。\n\n{exception.Message}",
                "ExusiAI Viewer",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }
    }

    private async Task<bool> SaveAsCurrentDocumentAsync()
    {
        if (document is not IEditableTextDocument editable || !textPreviewFullyLoaded)
            return false;

        var extension = Path.GetExtension(document.Info.FilePath);
        var dialog = new SaveFileDialog
        {
            Title = "另存为",
            FileName = Path.GetFileName(document.Info.FilePath),
            InitialDirectory = Path.GetDirectoryName(document.Info.FilePath),
            Filter = extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)
                ? "纯文本|*.txt|Markdown|*.md;*.markdown"
                : "Markdown|*.md;*.markdown|纯文本|*.txt",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog() != true)
            return false;

        try
        {
            await editable.SaveTextAsync(textPreview.Text, dialog.FileName);
            isDirty = false;
            await OpenAsync(dialog.FileName, skipPendingPrompt: true);
            status.Text = "已另存并切换到新文件。";
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            status.Text = $"另存为失败：{exception.Message}";
            MessageBox.Show(
                $"无法另存文档。\n\n{exception.Message}",
                "ExusiAI Viewer",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }
    }

    private async Task<bool> ResolvePendingChangesAsync()
    {
        if (!isDirty)
            return true;

        var result = MessageBox.Show(
            "当前文档有未保存的更改。是否先保存？",
            "ExusiAI Viewer",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning);

        return result switch
        {
            MessageBoxResult.Yes => await SaveCurrentDocumentAsync(),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    internal bool ConfirmCanClose()
    {
        if (!isDirty)
            return true;

        var result = MessageBox.Show(
            "当前文档有未保存的更改。关闭前是否保存？",
            "ExusiAI Viewer",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning);

        if (result == MessageBoxResult.Cancel)
            return false;
        if (result == MessageBoxResult.No)
            return true;
        if (document is not IEditableTextDocument editable || !textPreviewFullyLoaded)
            return false;

        try
        {
            var text = textPreview.Text;
            var path = document.Info.FilePath;
            Task.Run(async () => await editable.SaveTextAsync(text, path)).GetAwaiter().GetResult();
            isDirty = false;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(
                $"关闭前保存失败。\n\n{exception.Message}",
                "ExusiAI Viewer",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }
    }

    private async Task RefreshRecentFilesAsync()
    {
        recentFilesBox.Visibility = settings.RememberRecentFiles ? Visibility.Visible : Visibility.Collapsed;
        clearRecentButton.Visibility = settings.RememberRecentFiles ? Visibility.Visible : Visibility.Collapsed;
        recentEntries = settings.RememberRecentFiles ? await recentFilesStore.LoadAsync() : [];
        recentCount.Visibility = recentQuery.Visibility = recentFilesBox.Visibility;
        if (!settings.RememberRecentFiles || recentEntries.Count == 0) recentQuery.Clear();
        FilterRecentFiles();
    }

    private void FilterRecentFiles()
    {
        var filter = new RecentPathFilter(recentQuery.Text);
        var matches = recentEntries.Where(entry => filter.Matches(entry.Path)).ToArray();
        recentFilesBox.ItemsSource = settings.RememberRecentFiles ? matches : null;
        recentCount.Content = string.IsNullOrWhiteSpace(recentQuery.Text)
            ? $"筛选最近 ({matches.Length})"
            : matches.Length == 0 ? "无匹配 · 清空" : $"清空筛选 ({matches.Length})";
    }

    private Task RefreshWelcomeAsync()
    {
        SetWelcomeChrome(true);
        welcomeContent.Children.Clear();
        welcomeContent.Children.Add(new TextBlock
        {
            Text = "欢迎使用",
            FontSize = 28,
            FontWeight = FontWeights.SemiBold
        });
        welcomeContent.Children.Add(new TextBlock
        {
            Text = "打开文档并开始阅读",
            FontSize = 13,
            Margin = new Thickness(0, 5, 0, 24),
            Opacity = 0.72
        });

        welcomeContent.Children.Add(new TextBlock
        {
            Text = "开始",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        });

        var openTile = new Button
        {
            Width = 154,
            Height = 138,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(18),
            Cursor = Cursors.Hand,
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "▱", FontSize = 42, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 13) },
                    new TextBlock { Text = "打开文件", FontSize = 15, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center }
                }
            }
        };
        openTile.SetResourceReference(Control.BackgroundProperty, "SurfaceAltBrush");
        openTile.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
        openTile.Click += async (_, _) => await PickFileAsync();
        welcomeContent.Children.Add(openTile);

        var divider = new Border { Height = 1, Margin = new Thickness(0, 28, 0, 22) };
        divider.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
        welcomeContent.Children.Add(divider);
        welcomeContent.Children.Add(new TextBlock
        {
            Text = "最近使用",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10)
        });

        if (!settings.RememberRecentFiles)
        {
            welcomeContent.Children.Add(CreateWelcomeHint("最近文件记录已关闭。"));
            return Task.CompletedTask;
        }
        var recent = recentEntries;
        if (recent.Count == 0)
        {
            welcomeContent.Children.Add(CreateWelcomeHint("尚未打开文件。也可以将文件直接拖到窗口中。"));
            return Task.CompletedTask;
        }

        foreach (var item in recent)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = "▤", FontSize = 20, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center });
            var identity = new StackPanel();
            identity.Children.Add(new TextBlock { Text = item.DisplayName, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            identity.Children.Add(new TextBlock { Text = item.Path, FontSize = 11, Opacity = 0.62, TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(identity, 1);
            row.Children.Add(identity);

            var button = new Button { Content = row, Padding = new Thickness(12, 9, 12, 9) };
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.ToolTip = item.Path;
            button.Margin = new Thickness(0, 0, 0, 2);
            button.Background = Brushes.Transparent;
            button.BorderThickness = new Thickness(0, 0, 0, 1);
            button.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
            button.Click += async (_, _) => await OpenAsync(item.Path);
            var actions = new DockPanel();
            var copy = CreateSecondaryButton("复制路径");
            var pin = CreateSecondaryButton(item.Pinned ? "取消置顶" : "置顶");
            pin.ToolTip = "最多置顶 6 个文件";
            pin.Click += async (_, _) =>
            {
                pin.IsEnabled = false;
                try
                {
                    await recentFilesStore.SetPinnedAsync(item.Path, !item.Pinned);
                    if (disposed) return;
                    await RefreshRecentFilesAsync();
                    if (!disposed && welcomePanel.Visibility == Visibility.Visible && document is null)
                        await RefreshWelcomeAsync();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    MessageBox.Show(ex.Message, "最近文件", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                finally { pin.IsEnabled = true; }
            };
            var forget = CreateSecondaryButton("移除");
            forget.ToolTip = "仅从最近记录移除，保留原文件";
            copy.Click += (_, _) =>
            {
                try { Clipboard.SetText(item.Path); copy.Content = "已复制"; }
                catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "复制失败，请重试"; }
            };
            forget.Click += async (_, _) =>
            {
                forget.IsEnabled = false;
                try
                {
                    await recentFilesStore.RemoveAsync(item.Path);
                    if (disposed) return;
                    await RefreshRecentFilesAsync();
                    if (recentEntries.Any(entry => string.Equals(entry.Path, item.Path, StringComparison.OrdinalIgnoreCase)))
                        throw new IOException("记录仍存在，请检查历史文件写入权限后重试。");
                    if (!disposed && welcomePanel.Visibility == Visibility.Visible && document is null)
                        await RefreshWelcomeAsync();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    forget.IsEnabled = true;
                    forget.Content = "重试移除";
                    forget.ToolTip = ex.Message;
                }
            };
            foreach (var action in new[] { forget, copy, pin })
            {
                DockPanel.SetDock(action, Dock.Right);
                action.VerticalAlignment = VerticalAlignment.Center;
                action.Margin = new Thickness(5, 0, 0, 0);
                actions.Children.Add(action);
            }
            actions.Children.Add(button);
            welcomeContent.Children.Add(actions);
        }

        return Task.CompletedTask;
    }

    private static TextBlock CreateWelcomeHint(string text) => new()
    {
        Text = text,
        FontSize = 13,
        Opacity = 0.68,
        Margin = new Thickness(0, 6, 0, 0)
    };

    private void SetWelcomeChrome(bool visible)
    {
        if (topBar is not null) topBar.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        if (bottomBar is not null) bottomBar.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        if (documentCanvas is null) return;
        documentCanvas.Margin = visible ? new Thickness(0) : new Thickness(16);
        documentCanvas.CornerRadius = visible ? new CornerRadius(0) : new CornerRadius(10);
        documentCanvas.BorderThickness = visible ? new Thickness(0) : new Thickness(1);
    }

    internal bool LessonMenuOpen => lessonMode.IsDropDownOpen;
    internal bool LessonSelectorActive => LessonMenuOpen || lessonMode.IsKeyboardFocusWithin;

    private TimeSpan LessonDuration => TimeSpan.FromMinutes(lessonMode.SelectedIndex switch
    {
        1 => 1, 2 => 3, 3 => 5, 4 => 10, 5 => 15, _ => 0
    });

    private void ShowLessonTime()
    {
        var time = LessonCountdown.Display(LessonDuration, lessonClock.Elapsed);
        if (LessonDuration > TimeSpan.Zero && time == TimeSpan.Zero)
        {
            lessonTick.Stop();
            if (lessonClock.Running) lessonClock.Toggle();
            lessonToggle.Content = "时间到 · 重新开始";
            return;
        }
        lessonToggle.Content = $"{(lessonClock.Running ? "暂停" : "继续")} {(int)time.TotalMinutes:00}:{time.Seconds:00}";
    }

    private void ResetLessonTime()
    {
        lessonTick.Stop();
        lessonClock.Reset();
        lessonToggle.Content = LessonDuration == TimeSpan.Zero ? "开始计时" : $"开始 {LessonDuration.Minutes:00}:00";
    }

    private async Task CloseDocumentAsync()
    {
        StopShow();
        slideRequest++;
        slideTrail.Clear();
        trailIndex = -1;
        UpdateTrail();
        lessonMode.SelectedIndex = 0;
        ResetLessonTime();
        statisticsTimer.Stop();
        CloseVideo();
        pageNavigationCancellation?.Cancel();
        pageNavigationCancellation?.Dispose();
        pageNavigationCancellation = null;
        fileWatcher?.Dispose();
        fileWatcher = null;
        loadCancellation?.Cancel();
        loadCancellation?.Dispose();
        loadCancellation = null;

        searchGeneration++;
        await tableGate.WaitAsync();
        try
        {
            if (tablePages is not null) await tablePages.DisposeAsync();
            tablePages = null;
        }
        finally { tableGate.Release(); }

        if (document is not null) await document.DisposeAsync();
        document = null;
        loadingTextPreview = true;
        textPreview.Clear();
        loadingTextPreview = false;
        tablePreview.Clear();
        searchResults.Clear();
        slideVisualCanvas.Children.Clear();
        slideBody.Text = string.Empty;
        slideTitle.Text = string.Empty;
        textPreview.IsReadOnly = true;
        textStatistics.Visibility = Visibility.Collapsed;
        textPreviewFullyLoaded = false;
        isDirty = false;
        externalChangePending = false;
        documentInfoPane.Visibility = Visibility.Collapsed;
        slideNavigationPane.Visibility = Visibility.Collapsed;
        slideThumbnails.Clear();
        markdownOutline.Clear();
        markdownBlocksByLine.Clear();
        markdownParseResult = null;
        richTextData = [];
        isMarkdownDocument = false;
        markdownPreviewMode = false;
        pagePreviewMode = false;
        markdownPreview.Visibility = Visibility.Collapsed;
        markdownPreview.Document = new FlowDocument();
        pagePreview.Visibility = Visibility.Collapsed;
        pagePreview.Document = null;
        pdfPageScroll.Visibility = Visibility.Collapsed;
        pdfPagesPanel.Children.Clear();
        pdfLastLoadedPage = 0;
        pageViewButton.Visibility = Visibility.Collapsed;
        pageOrientationButton.Visibility = Visibility.Collapsed;
        pageSpreadButton.Visibility = Visibility.Collapsed;
        pageJumpSlider.Visibility = Visibility.Collapsed;
        pageJumpLabel.Visibility = Visibility.Collapsed;
        reloadButton.SetResourceReference(Button.BackgroundProperty, "SurfaceAltBrush");
        UpdateEditingUi();
        UpdateDocumentCommandState();
    }

    private static Button CreatePrimaryButton(string text)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(14, 7, 14, 7),
            MinHeight = 32
        };
        button.SetResourceReference(Button.BackgroundProperty, "AccentBrush");
        button.Foreground = Brushes.White;
        return button;
    }

    private static Button CreateSecondaryButton(string text)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(12, 7, 12, 7),
            MinHeight = 32
        };
        button.SetResourceReference(Button.BackgroundProperty, "SurfaceAltBrush");
        button.SetResourceReference(Button.ForegroundProperty, "TextPrimaryBrush");
        return button;
    }

    private static Button CreateRibbonTabButton(string text)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(13, 5, 13, 5),
            MinHeight = 30,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent
        };
        button.SetResourceReference(Button.ForegroundProperty, "TextPrimaryBrush");
        return button;
    }

    private static Border CreateSeparator()
    {
        var separator = new Border
        {
            Width = 1,
            Height = 22,
            Margin = new Thickness(5, 5, 13, 5),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.65
        };
        separator.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
        return separator;
    }

    private static void AddCommand(Panel panel, FrameworkElement element)
    {
        element.Margin = new Thickness(0, 0, 8, 4);
        panel.Children.Add(element);
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return string.Create(CultureInfo.CurrentCulture, $"{value:0.##} {units[unit]}");
    }

    internal async Task ReleaseResourcesAsync()
    {
        shuttingDown = true;
        loadCancellation?.Cancel();
        operationCancellation?.Cancel();
        if (activeOpenOperation is { } pending) await pending;
        await CloseDocumentAsync();
        Dispose();
    }

    public void Dispose()
    {
        if (disposed) return;
        StopShow();
        disposed = true;
        lessonTick.Stop();
        CloseVideo();
        loadCancellation?.Cancel();
        loadCancellation?.Dispose();
        loadCancellation = null;
        operationCancellation?.Cancel();
        statisticsTimer.Stop();
        fileWatcher?.Dispose();
        fileWatcher = null;
        GC.SuppressFinalize(this);
    }

    private sealed record SearchResultOption(ViewerSearchHit Hit)
    {
        public string DisplayText => Hit.Kind switch
        {
            ViewerSearchLocationKind.Page => $"第 {Hit.PrimaryIndex:N0} 页  ·  {Hit.Snippet}",
            ViewerSearchLocationKind.Slide => $"幻灯片 {Hit.PrimaryIndex:N0}  ·  {Hit.Snippet}",
            ViewerSearchLocationKind.Row => $"{new TableCellAddress(Hit.PrimaryIndex, Hit.SecondaryIndex)}  ·  {Hit.Snippet}",
            _ => $"字符 {Hit.PrimaryIndex + 1:N0}  ·  {Hit.Snippet}"
        };
    }

    private sealed record SlideThumbnailOption(int SlideNumber, string Summary)
    {
        public string DisplayText => $"{SlideNumber:N0}  {Summary}";
    }

    private sealed record MarkdownOutlineOption(int SourceLine, int Level, string Title)
    {
        public string DisplayText => $"{new string('　', Math.Max(0, Level - 1))}{Title}";
    }
}
