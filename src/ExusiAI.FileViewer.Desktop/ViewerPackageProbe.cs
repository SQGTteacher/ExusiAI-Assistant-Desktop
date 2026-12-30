using System.Windows.Controls;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ExusiAI.FileViewer.Core;
using LibVLCSharp.Shared;

namespace ExusiAI.FileViewer.Desktop;

// Explicit diagnostic mode: exercises the installed program without displaying a visible window.
internal static class ViewerPackageProbe
{
    public static async Task RunAsync(string fixtures, string report)
    {
        var root = Path.GetFullPath(AppContext.BaseDirectory);
        var assemblies = new[] { typeof(object).Assembly, typeof(System.Windows.Window).Assembly,
            typeof(CodePagesEncodingProvider).Assembly, Assembly.Load("System.Configuration.ConfigurationManager") };
        foreach (var assembly in assemblies)
            Require(Path.GetFullPath(assembly.Location).StartsWith(root, StringComparison.OrdinalIgnoreCase),
                "Runtime loaded outside the package: " + assembly.Location);
        using (var config = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root, "ExusiAI.FileViewer.Desktop.runtimeconfig.json"))))
        {
            var options = config.RootElement.GetProperty("runtimeOptions");
            Require(options.TryGetProperty("includedFrameworks", out _) && !options.TryGetProperty("framework", out _) &&
                !options.TryGetProperty("frameworks", out _), "The viewer is not self-contained.");
        }
        Require(!Directory.EnumerateFiles(root, "*.exe", SearchOption.AllDirectories)
            .Any(path => !path.Equals(Path.Combine(root, "ExusiAI.FileViewer.Desktop.exe"), StringComparison.OrdinalIgnoreCase)),
            "Third-party executable found in viewer package.");

        var directory = Path.Combine(Path.GetTempPath(), "exusiai-package-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var checks = new List<string>();
        try
        {
            var ppt = await ExtractAsync(fixtures, directory, "sample.ppt");
            await using (var document = await new LegacyPptFileViewerProvider().OpenAsync(ppt, ViewerOpenOptions.Default, CancellationToken.None))
            {
                var slides = (ISlidePreviewDocument)document;
                Require(slides.SlideCount > 0, "PPT has no slides.");
                var slide = await slides.ReadSlideAsync(1);
                Require(slide.Visual != null && !string.IsNullOrWhiteSpace(slide.Text), "PPT render failed.");
                Require((await ViewerSearchService.SearchAsync(document, slide.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0])).Length > 0, "PPT search failed.");
                checks.Add("PPT conversion, slide visual and search");
            }
            var doc = await ExtractAsync(fixtures, directory, "sample.doc");
            await using (var document = await new LegacyDocFileViewerProvider().OpenAsync(doc, ViewerOpenOptions.Default, CancellationToken.None))
            {
                await CheckTextAsync(document, "simple");
                checks.Add("DOC text and search");
            }
            var docx = Path.Combine(directory, "sample.docx");
            using (var archive = ZipFile.Open(docx, ZipArchiveMode.Create))
            {
                WritePart(archive, "[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
                WritePart(archive, "word/document.xml", "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>PackageBodyMarker</w:t></w:r></w:p><w:tbl><w:tr><w:tc><w:p><w:r><w:t>PackageTableMarker</w:t></w:r></w:p></w:tc></w:tr></w:tbl></w:body></w:document>");
            }
            await using (var document = await new DocxFileViewerProvider().OpenAsync(docx, ViewerOpenOptions.Default, CancellationToken.None))
            {
                await CheckTextAsync(document, "PackageBodyMarker");
                await CheckTextAsync(document, "PackageTableMarker");
            }
            var grades = Path.Combine(directory, "grades.csv");
            await File.WriteAllLinesAsync(grades, Enumerable.Range(1, 605).Select(i => $"student,{i}"));
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(async () =>
            {
                using var gradePage = new FileViewerPage(new ViewerSettings(RememberRecentFiles: false));
                await gradePage.OpenFileAsync(grades);
                await gradePage.RunTableActionAsync(false);
                Require(gradePage.HasFullTable(605), "Whole-table load missed later CSV pages.");
                var session = await TableEditSession.OpenAsync(grades);
                var editor = new TableEditorWindow(session) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
                try
                {
                    editor.Show();
                    editor.UpdateLayout();
                    var panel = (DockPanel)editor.Content;
                    var tools = panel.Children.OfType<WrapPanel>().Single(p => p.Name == "TableEditTools");
                    var search = panel.Children.OfType<WrapPanel>().Single(p => p.Name == "TableFindTools");
                    void Click(string label) => tools.Children.OfType<Button>().Single(b => Equals(b.Content, label))
                        .RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                    var grid = panel.Children.OfType<DataGrid>().Single();
                    Require(search.Visibility == System.Windows.Visibility.Collapsed,
                        "Find bar should start hidden.");
                    Click("查找替换");
                    Require(search.Visibility == System.Windows.Visibility.Visible,
                        "Find command did not reveal its toolbar.");
                    search.Children.OfType<Button>().Single(b => Equals(b.Content, "关闭"))
                        .RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                    Require(search.Visibility == System.Windows.Visibility.Collapsed, "Find bar did not close.");
                    editor.UpdateLayout();
                    Require(grid.BeginEdit(), "Cannot start an inline edit.");
                    var input = grid.Columns[1].GetCellContent(grid.Items[0]) as TextBox
                        ?? throw new InvalidOperationException("Inline editor was not a text box.");
                    Require(input.AcceptsReturn, "Inline text editor must accept multiline clipboard fields.");
                    input.Text = "edited\r\nsecond";
                    Require(grid.CommitEdit(DataGridEditingUnit.Cell, true) &&
                        grid.CommitEdit(DataGridEditingUnit.Row, true) && session.Rows[0][0] == "edited\r\nsecond",
                        "Inline edit did not reach the source session.");
                    Click("撤销");
                    grid.SelectedCells.Add(new DataGridCellInfo(grid.Items[1], grid.Columns[1]));
                    grid.SelectedCells.Add(new DataGridCellInfo(grid.Items[0], grid.Columns[0]));
                    Require(editor.Selection(2).Length == 2, "Row numbering consumed the data selection budget.");
                    Click("清空选区");
                    Require(session.Rows[0][0] == "" && session.Rows[1][0] == "" &&
                        session.Rows[2][0] == "student", "Selection clear affected the wrong range.");
                    Click("撤销");
                    Click("上插行");
                    Click("右插列");
                    Require(session.Rows.Count == 606 && session.Width == 3, "Editing toolbar failed to insert.");
                    Click("撤销");
                    Click("撤销");
                    Require(!session.Dirty && session.Width == 2, "Undo did not return to source.");
                    Click("重做");
                    Click("删除行");
                    Require(session.Rows.Count == 605, "Redo or delete failed.");
                }
                finally
                {
                    var tableGrid = ((DockPanel)editor.Content).Children.OfType<DataGrid>().Single();
                    tableGrid.CancelEdit(DataGridEditingUnit.Cell);
                    tableGrid.CancelEdit(DataGridEditingUnit.Row);
                    while (session.CanUndo) session.Undo();
                    editor.Close();
                }
            }).Task.Unwrap();

            var workbook = await ExtractAsync(fixtures, directory, "schedule.xlsx");
            var editedPath = Path.Combine(directory, "edited.xlsx");
            var edits = new WorkbookEdits(workbook);
            edits.Set("说明", "A1", "新的标题 _x0041_", false);
            edits.Set("课表", "C2", "0.875", true);
            await edits.PasteAsync("课表", "H8", "001\t42\n张三\t99");
            edits.Resize("课表", true, [9], 26);
            edits.Resize("课表", false, [9], 31);
            edits.Format("课表", ["C2", "I9"], new WorkbookEdits.Appearance(true, 14, "FF185ABC", "FFFFEDAB", "Arial", "center", true));
            edits.Undo();
            Require(edits.Get("课表", "I9").Style == null, "Workbook format undo failed.");
            edits.Redo();
            edits.Save(editedPath);
            var reopened = new WorkbookEdits(editedPath);
            var appearance = reopened.Look("课表", "I9");
            Require(reopened.Dimension("课表", true, 9) == 26 && reopened.Dimension("课表", false, 9) == 31 &&
                appearance.Family == "Arial" && appearance.Align == "center" && appearance.Border == true &&
                appearance.Bold == true && appearance.Size == 14 && appearance.Ink == "FF185ABC" &&
                appearance.Fill == "FFFFEDAB" && reopened.Get("课表", "I9").Value == "99" &&
                reopened.Get("课表", "H8").Value == "001", "Blank-cell paste/style roundtrip failed.");
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                reopened.Resize("课表", true, Enumerable.Range(1, 32), 1);
                var window = new WorkbookEditorWindow(reopened, "课表") { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    var cells = ((DockPanel)window.Content).Children.OfType<DataGrid>().Single();
                    Require(cells.Columns.Count > 33 && cells.Items.Count >= 200 && cells.BeginEdit(), "XLSX grid edit failed.");
                    var input = cells.Columns[1].GetCellContent(cells.Items[0]) as TextBox
                        ?? throw new InvalidOperationException("XLSX inline editor missing.");
                    input.Text = "标题测试";
                    Require(cells.CommitEdit(DataGridEditingUnit.Cell, true) && cells.CommitEdit(DataGridEditingUnit.Row, true) &&
                        reopened.Get("课表", "A1").Value == "标题测试", "XLSX edit did not commit.");
                    var fx = ((DockPanel)window.Content).Children.OfType<DockPanel>().Single();
                    var editor = fx.Children.OfType<TextBox>().Single();
                    cells.ScrollIntoView(cells.Items[10], cells.Columns[10]);
                    window.UpdateLayout();
                    cells.SelectedCells.Clear();
                    cells.CurrentCell = new DataGridCellInfo(cells.Items[10], cells.Columns[10]);
                    if (!cells.SelectedCells.Contains(cells.CurrentCell)) cells.SelectedCells.Add(cells.CurrentCell);
                    Require(cells.BeginEdit(), "Could not start grid edit before template insertion.");
                    var inline = cells.Columns[10].GetCellContent(cells.Items[10]) as TextBox
                        ?? throw new InvalidOperationException("Missing J11 editor.");
                    inline.Text = "25";
                    fx.Children.OfType<Button>().Single(b => Equals(b.Content, "插入函数"))
                        .RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                    Require(editor.Text == "=SUM(A1:A10)" && editor.SelectedText == "A1:A10" &&
                        reopened.Get("课表", "J11").Value == "25", "Function insertion must only edit the draft.");
                    editor.SelectedText = "I8:I9";
                    Require(editor.Text == "=SUM(I8:I9)", $"Unexpected draft after replacing the range: {editor.Text}");
                    fx.Children.OfType<Button>().Single(b => Equals(b.Content, "应用公式")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                    window.UpdateLayout();
                    Require(cells.CurrentCell.Item == cells.Items[10] && cells.CurrentCell.Column == cells.Columns[10] &&
                        reopened.Display("课表", "J11") == "141" && editor.Text == "=SUM(I8:I9)",
                         $"Formula bar did not commit the sum. J11={reopened.Display("课表", "J11")}, draft={editor.Text}");
                    editor.Text = "=IFERROR(IF(COUNTIF(I8:I9,\">=60\")>0,ROUND(SUMIF(I8:I9,\">=60\")/2,0),1/0),0)";
                    fx.Children.OfType<Button>().Single(b => Equals(b.Content, "应用公式")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                    window.UpdateLayout();
                    Require(reopened.Display("课表", "J11") == "50", "Conditional formula bar calculation failed.");
                    void ClickLayout(string caption)
                    {
                        var button = ((DockPanel)window.Content).Children.OfType<WrapPanel>().Single()
                            .Children.OfType<Button>().Single(b => Equals(b.Content, caption));
                        button.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                        window.UpdateLayout();
                    }
                    cells.ScrollIntoView(cells.Items[10], cells.Columns[10]);
                    window.UpdateLayout();
                    var countBeforeToggle = reopened.Count;
                    ClickLayout("显示公式");
                    Require(cells.Columns[10].GetCellContent(cells.Items[10]) is TextBlock raw && raw.Text == editor.Text,
                        "Grid did not display the formula source.");
                    ClickLayout("显示结果");
                    Require(cells.Columns[10].GetCellContent(cells.Items[10]) is TextBlock calculated &&
                        calculated.Text == "50" && reopened.Count == countBeforeToggle, "Formula result view did not recover.");
                    cells.SelectedCells.Clear();
                    cells.SelectedCells.Add(new DataGridCellInfo(cells.Items[11], cells.Columns[10]));
                    cells.SelectedCells.Add(new DataGridCellInfo(cells.Items[11], cells.Columns[11]));
                    ClickLayout("合并单元格");
                    Require(reopened.Get("课表", "K12").Locked.Length > 0, "Merge did not protect K12.");
                    cells.CurrentCell = new DataGridCellInfo(cells.Items[11], cells.Columns[11]);
                    ClickLayout("拆分单元格");
                    Require(reopened.Get("课表", "K12").Locked.Length == 0, "Unmerge did not release K12.");
                    var toolbar = ((DockPanel)window.Content).Children.OfType<WrapPanel>().Single();
                    var location = toolbar.Children.OfType<TextBox>().Single(t => t.Name == "WorkbookAddress");
                    var tabs = toolbar.Children.OfType<ComboBox>().Single(t => t.Name == "WorkbookSheet");
                    location.Text = "说明!B2:C3";
                    ClickLayout("定位");
                    Require(Equals(tabs.SelectedItem, "说明") && cells.SelectedCells.Count == 4,
                        "Qualified range selection failed.");
                    tabs.SelectedItem = "课表";
                    window.UpdateLayout();
                    tabs.SelectedItem = "说明";
                    window.UpdateLayout();
                    Require(location.Text == "B2", $"Sheet cursor not restored: {location.Text}");
                }
                finally
                {
                    for (int i = 0; i < 7 && reopened.Count > 0; i++) reopened.Undo();
                    window.Close();
                }
            });
            Require(reopened.Cells("说明").Single().Value == "新的标题 _x0041_", "Workbook text edit lost.");
            await using (var editedBook = await new XlsxFileViewerProvider().OpenAsync(editedPath, ViewerOpenOptions.Default, CancellationToken.None))
            {
                Require((await ViewerSearchService.SearchAsync(editedBook, "_x0041_")).Length == 1,
                    "Literal SpreadsheetML escape did not survive preview.");
                ((IWorkbookPreviewDocument)editedBook).SelectWorksheet(1);
                Require((await ViewerSearchService.SearchAsync(editedBook, "87.5%")).Length == 1, "Edited percentage lost its style.");
            }
            await using (var document = await new XlsxFileViewerProvider().OpenAsync(workbook, ViewerOpenOptions.Default, CancellationToken.None))
            {
                var sheets = (IWorkbookPreviewDocument)document;
                sheets.SelectWorksheet(1);
                Require((await ViewerSearchService.SearchAsync(document, "2026-09-01")).Length == 1, "XLSX date search failed.");
                var csv = Path.Combine(directory, "schedule.csv");
                await ViewerDocumentExporter.ExportAsync(document, csv);
                Require((await File.ReadAllTextAsync(csv)).Contains("2026-09-01,08:30,92.8%,000042,27:15:00,", StringComparison.Ordinal),
                    "XLSX display export failed.");
                await foreach (var batch in sheets.ReadPagesAsync())
                {
                    System.Windows.Application.Current.Dispatcher.Invoke(() => CheckTableGrid(batch));
                    break;
                }
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => CheckTableRibbonAsync(csv)).Task.Unwrap();
                var tsv = Path.Combine(directory, "schedule.tsv");
                await ViewerDocumentExporter.ExportAsync(document, tsv);
                Require((await File.ReadAllTextAsync(tsv)).Contains("2026-09-01\t08:30\t92.8%\t000042\t27:15:00\t", StringComparison.Ordinal),
                    "XLSX to TSV export failed.");
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => CheckTableRibbonAsync(tsv)).Task.Unwrap();
                checks.Add("Open XML: DOCX paragraphs, XLSX formatted cells, search, CSV/TSV export, WPF grid selection and Go To ribbon with filtered search");
            }
            var pdf = Path.Combine(directory, "sample.pdf");
            await WritePdfAsync(pdf);
            await using (var document = await new PdfFileViewerProvider().OpenAsync(pdf, ViewerOpenOptions.Default, CancellationToken.None))
            {
                var page = await ((IPagedPreviewDocument)document).ReadPageAsync(1);
                Require(page.Width > 0 && page.Height > 0 && page.Pixels.Length == page.Width * page.Height * 4, "PDF render failed.");
                Require((await ViewerSearchService.SearchAsync(document, "PackagePdfMarker")).Length > 0, "PDF search failed.");
                checks.Add("PDF native rendering and search");
            }
            LibVLCSharp.Shared.Core.Initialize(Path.Combine(root, "libvlc", "win-x64"));
            foreach (var name in new[] { "video.mp4", "video.webm" })
            {
                var path = await ExtractAsync(fixtures, directory, name);
                await using var document = await new VideoFileViewerProvider().OpenAsync(path, ViewerOpenOptions.Default, CancellationToken.None);
                await DecodeAsync(path);
                checks.Add(name + " decoded at least two frames with packaged LibVLC");
            }
            await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
            {
                success = true, runtimeAssemblies = assemblies.Select(a => a.Location), checks
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static async Task CheckTableRibbonAsync(string path)
    {
        var page = new FileViewerPage(new ViewerSettings(RememberRecentFiles: false));
        try
        {
            await page.OpenFileAsync(path);
            if (!page.CanGoToLocation ||
                System.Windows.LogicalTreeHelper.FindLogicalNode(page, "GoToLocation") is not System.Windows.Controls.TextBox box ||
                box.Parent is not System.Windows.Controls.Panel group)
                throw new InvalidOperationException("Table navigation box missing.");

            // No HWND in the package probe. Check the ribbon state and selection, not OS keyboard focus.
            Require(group.Visibility == System.Windows.Visibility.Collapsed, "Expected the initial Home ribbon.");
            box.Text = "B12";
            page.FocusGoToLine();
            Require(group.Visibility == System.Windows.Visibility.Visible && box.Visibility == System.Windows.Visibility.Visible &&
                box.IsEnabled && box.SelectedText == "B12", "Go To did not reveal and select the address.");
            page.FocusSearch();
            Require(group.Visibility == System.Windows.Visibility.Collapsed, "Find did not restore the Home ribbon.");

            if (System.Windows.LogicalTreeHelper.FindLogicalNode(page, "SearchQuery") is not System.Windows.Controls.TextBox query ||
                System.Windows.LogicalTreeHelper.FindLogicalNode(page, "SearchMatches") is not System.Windows.Controls.ListBox matches ||
                System.Windows.LogicalTreeHelper.FindLogicalNode(page, "WholeCell") is not System.Windows.Controls.CheckBox whole)
                throw new InvalidOperationException("Missing search controls.");
            query.Text = "2026";
            await page.NavigateSearchAsync(false);
            Require(matches.SelectedIndex == 0, "First F3 missed the first result.");
            whole.IsChecked = true;
            Require(matches.Items.Count == 0, "Old search survived a filter change.");
            query.Text = "2026-09-01";
            await page.NavigateSearchAsync(true);
            Require(matches.Items.Count > 0 && matches.SelectedIndex == matches.Items.Count - 1, "Reverse search failed.");
            query.Clear();
            Require(matches.Items.Count == 0, "Old search survived clearing the query.");
        }
        finally { await page.ReleaseResourcesAsync(); }
    }

    private static void CheckTableGrid(TabularPage page)
    {
        var table = new TablePreviewGrid();
        table.Append(page);
        table.Measure(new System.Windows.Size(900, 480));
        table.Arrange(new System.Windows.Rect(0, 0, 900, 480));
        table.UpdateLayout();
        Require(table.SelectCell(new(2, 3)) && table.SelectedAddress == "C2" && table.SelectedValue == "92.8%",
            "Grid did not select the formatted percentage.");
        table.Append(new TabularPage(2, [System.Collections.Immutable.ImmutableArray.CreateRange(
            Enumerable.Repeat("", 64).Append("wide"))], true) { SourceRows = [10000] });
        Require(table.VisibleColumnCount == 64 && table.SelectCell(new(10000, 65)) &&
            table.SelectedAddress == "BM10000" && table.SelectedValue == "wide" && table.VisibleColumnCount == 1,
            "Grid did not switch column groups for a sparse row.");
        Require(!table.SelectCell(new(5, 1)) && table.SelectedValue == "wide" &&
            table.SelectCell(new(2, 1)) && table.SelectedValue == "2026-09-01",
            "Missing row or return to first column group changed the wrong selection.");
        table.Clear();
        Require(table.RowCount == 0 && table.VisibleColumnCount == 0 && table.SelectedValue.Length == 0,
            "Grid retained the previous worksheet.");

        var empty = table.StatisticsText;
        table.Append(new TabularPage(1, [System.Collections.Immutable.ImmutableArray.CreateRange(
            Enumerable.Repeat("", 64).Concat(new[] { "60", "缺考", "100" }))], true) { SourceRows = [42] });
        Require(table.SelectCell(new(42, 65)), "Unable to select the first grade in group two.");
        var grid = table.Children.OfType<System.Windows.Controls.DataGrid>().Single();
        var row = grid.Items[0];
        grid.SelectedCells.Add(new System.Windows.Controls.DataGridCellInfo(row, grid.Columns[3]));
        grid.SelectedCells.Add(new System.Windows.Controls.DataGridCellInfo(row, grid.Columns[0]));
        Require(table.StatisticsText == "已选 2 格   数值 2   合计 160   平均 80   最小 60   最大 100",
            "Multi-selection statistics included the row header or used the wrong column group.");
        Require(table.SelectCell(new(42, 1)) && table.StatisticsText == "已选 1 格   数值 0",
            "Navigation retained previous selection totals.");
        table.Clear();
        Require(table.StatisticsText == empty, "Clearing the table retained selection statistics.");
        CheckTableView(table, grid);
    }

    private static void CheckTableView(TablePreviewGrid table, DataGrid grid)
    {
        var tools = table.Children.OfType<WrapPanel>().Single();
        var freeze = tools.Children.OfType<CheckBox>().First();
        var auto = tools.Children.OfType<CheckBox>().Last();
        var target = tools.Children.OfType<ComboBox>().First();
        var mode = tools.Children.OfType<ComboBox>().Last();
        var query = tools.Children.OfType<TextBox>().Single();
        void Click(string title) => tools.Children.OfType<Button>().Single(b => Equals(b.Content, title))
            .RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
        void Expect(params string[] names)
        {
            var printed = table.PrintText(4096).Split(Environment.NewLine, StringSplitOptions.None);
            Require(printed.Select(line => line.Split("  │  ")[0]).SequenceEqual(names),
                $"Unexpected table view: {string.Join(", ", printed)}");
        }

        table.Append(new TabularPage(1, [["姓名", "班级", "成绩"], ["甲", "A", "10"],
            ["乙", "B", "2"], ["丙", "A"]], false) { SourceRows = [1, 3, 4, 8] });
        freeze.IsChecked = true;
        freeze.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
        Require(grid.Items.Count == 3 && Equals(grid.Columns[3].Header, "C\n成绩"),
            "The frozen row was not moved to the column headers.");
        target.SelectedIndex = 2;
        Click("升序");
        Expect("姓名", "乙", "甲", "丙");
        Click("降序");
        Expect("姓名", "甲", "乙", "丙");
        target.SelectedIndex = 1;
        query.Text = "a";
        Click("筛选");
        Expect("姓名", "甲", "丙");
        table.Append(new TabularPage(5, [["丁", "A", "12"], ["戊", "B", "90"], ["己", "A", "10"]], true)
            { SourceRows = [9, 10, 11] });
        Expect("姓名", "丁", "甲", "己", "丙");
        auto.IsChecked = true;
        auto.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
        Require(grid.Columns[1].Width.IsAuto && grid.Columns[1].MaxWidth == 460, "Auto width not applied.");
        Require(table.SelectCell(new(9, 3)) && table.SelectedAddress == "C9" && table.SelectedValue == "12",
            "Sorted selection lost the source address.");
        query.Text = "absent";
        Click("筛选");
        Require(grid.Items.Count == 0 && table.SelectedValue == "", "Empty filter retained stale cells.");
        Require(table.SelectCell(new(4, 3)) && table.SelectedValue == "2" && grid.Items.Count == 6,
            "Jump did not reveal a filtered row.");
        Click("重置视图");
        Expect("姓名", "甲", "乙", "丙", "丁", "戊", "己");
        Require(Equals(grid.Columns[3].Header, "C") && freeze.IsChecked == false, "Reset retained a frozen header.");
        table.Clear();
        table.Append(new TabularPage(1, [["名字", "分数"], ["甲", "-1.5"], ["乙", "10"]], false));
        freeze.IsChecked = true;
        freeze.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
        target.SelectedIndex = 1;
        Click("降序");
        mode.SelectedItem = "区间";
        query.Text = "-1.5..10";
        Click("筛选");
        table.ReplaceAll([new TabularPage(1, [["名字", "分数"], ["甲", "-1.5"], ["乙", "10"]], false),
            new TabularPage(4, [["丙", "6"], ["丁", "缺考"], ["戊", "11"], ["己", ""]], true)]);
        Expect("名字", "乙", "丙", "甲");
        Require(table.Snapshot().Select(r => r[0]).SequenceEqual(new[] { "名字", "乙", "丙", "甲" }),
            "Result snapshot lost header or sorted row order.");
        query.Text = "10..5";
        Click("筛选");
        Expect("名字", "乙", "丙", "甲");
        mode.SelectedItem = "≥";
        query.Text = "10";
        Click("筛选");
        Expect("名字", "戊", "乙");
        table.Clear();
        table.Append(new TabularPage(1, [["first", "1"], ["second", "2"]], true));
        Expect("first", "second");
    }

    private static async Task CheckTextAsync(ViewerDocument document, string marker)
    {
        var text = new StringBuilder();
        await foreach (var chunk in ((ITextPreviewDocument)document).ReadChunksAsync()) text.Append(chunk.Text);
        Require(text.ToString().Contains(marker, StringComparison.OrdinalIgnoreCase), "Missing text: " + marker);
        Require((await ViewerSearchService.SearchAsync(document, marker)).Length > 0, "Search failed: " + marker);
    }

    private static async Task DecodeAsync(string path)
    {
        using var vlc = new LibVLC("--no-audio", "--no-video-title-show", "--avcodec-hw=none");
        var buffer = Marshal.AllocHGlobal(64 * 64 * 4);
        try
        {
            using var player = new MediaPlayer(vlc);
            var decoded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var count = 0;
            player.SetVideoFormat("RV32", 64, 64, 256);
            player.SetVideoCallbacks((_, planes) => { Marshal.WriteIntPtr(planes, buffer); return IntPtr.Zero; }, null,
                (_, _) => { if (Interlocked.Increment(ref count) >= 2) decoded.TrySetResult(); });
            player.EncounteredError += (_, _) => decoded.TrySetException(new IOException("Video decoding failed: " + path));
            using var media = new Media(vlc, path, FromType.FromPath);
            Require(player.Play(media), "Video playback failed to start.");
            try { await decoded.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
            finally { player.Stop(); }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static async Task<string> ExtractAsync(string fixtures, string directory, string name)
    {
        var source = Path.Combine(fixtures, name + ".gz.base64");
        Require(new FileInfo(source).Length <= 2 * 1024 * 1024, "Fixture exceeds encoded size limit.");
        using var compressed = new MemoryStream(Convert.FromBase64String(await File.ReadAllTextAsync(source)));
        using var input = new GZipStream(compressed, CompressionMode.Decompress);
        var path = Path.Combine(directory, name);
        await using var output = File.Create(path);
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer)) > 0)
        {
            Require(output.Length + read <= 16 * 1024 * 1024, "Fixture exceeds expanded size limit.");
            await output.WriteAsync(buffer.AsMemory(0, read));
        }
        return path;
    }

    private static void WritePart(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(text);
    }

    private static async Task WritePdfAsync(string path)
    {
        const string data = "BT /F1 18 Tf 20 150 Td (PackagePdfMarker) Tj ET";
        var objects = new[] { "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", $"<< /Length {data.Length} >>\nstream\n{data}\nendstream" };
        var content = "%PDF-1.4\n";
        var offsets = new List<int>();
        for (var index = 0; index < objects.Length; index++)
        {
            offsets.Add(content.Length);
            content += $"{index + 1} 0 obj\n{objects[index]}\nendobj\n";
        }
        var xref = content.Length;
        content += "xref\n0 6\n0000000000 65535 f \n";
        foreach (var offset in offsets) content += offset.ToString("0000000000", System.Globalization.CultureInfo.InvariantCulture) + " 00000 n \n";
        content += $"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n";
        await File.WriteAllBytesAsync(path, Encoding.ASCII.GetBytes(content));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
