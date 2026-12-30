using System.IO.Compression;
using System.Xml.Linq;
using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class WorkbookEditsTests
{
    [Fact]
    public void MergeHistoryAndWorksheetXmlRoundTrip()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "merge.xlsx");
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                void Add(string name, string xml)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(xml);
                }
                Add("xl/workbook.xml", $"<workbook xmlns='{ns}' xmlns:r='urn:rel'><sheets><sheet name='A' r:id='a'/><sheet name='B' r:id='b'/></sheets></workbook>");
                Add("xl/_rels/workbook.xml.rels", "<Relationships><R Id='a' Type='t/worksheet' Target='a.xml'/><R Id='b' Type='t/worksheet' Target='b.xml'/></Relationships>");
                Add("xl/a.xml", $"<worksheet xmlns='{ns}'><dimension ref='A1:B1'/><sheetData><row r='1'><c r='A1'><v>42</v></c><c r='B1' s='3'/></row></sheetData><printOptions/></worksheet>");
                Add("xl/b.xml", $"<worksheet xmlns='{ns}'><sheetData/><mergeCells count='1'><mergeCell ref='C1:D2'/></mergeCells></worksheet>");
            }
            var book = new WorkbookEdits(path);
            book.Merge("A", new(1, 1), new(2, 3));
            Assert.Throws<InvalidOperationException>(() => book.Set("A", "B1", "x", false));
            Assert.Throws<InvalidOperationException>(() => book.Merge("A", new(2, 3), new(3, 4)));
            Assert.Throws<InvalidDataException>(() => book.Merge("A", new(4, 1), new(4, 1)));
            book.Unmerge("B", new(2, 4));
            book.Undo();
            Assert.Single(book.Merges("B"));
            book.Undo();
            Assert.Equal(0, book.Count);
            book.Redo();
            book.Redo();
            book.Save();
            using (var zip = ZipFile.OpenRead(path))
            {
                using var stream = zip.GetEntry("xl/a.xml")!.Open();
                var xml = XDocument.Load(stream);
                var group = xml.Descendants(ns + "mergeCells").Single();
                Assert.Equal("1", (string?)group.Attribute("count"));
                Assert.Equal("A1:C2", (string?)group.Element(ns + "mergeCell")!.Attribute("ref"));
                Assert.Equal("A1:C2", (string?)xml.Descendants(ns + "dimension").Single().Attribute("ref"));
                Assert.Equal(ns + "printOptions", group.ElementsAfterSelf().First().Name);
                Assert.Equal("3", (string?)xml.Descendants(ns + "c").Last().Attribute("s"));
            }
            var copy = new WorkbookEdits(path);
            Assert.Empty(copy.Merges("B"));
            Assert.Equal("42", copy.Get("A", "A1").Value);
            Assert.NotEmpty(copy.Get("A", "C2").Locked);
            copy.Unmerge("A", new(1, 2));
            copy.Set("A", "B1", " ", false);
            Assert.Throws<InvalidOperationException>(() => copy.Merge("A", new(1, 1), new(1, 2)));
            copy.Save();
            var final = new WorkbookEdits(path);
            Assert.Empty(final.Merges("A"));
            Assert.Equal(" ", final.Get("A", "B1").Value);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void FormulaEditsRecalculateAndRoundTrip()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "formulas.xlsx");
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                void Add(string name, string xml)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(xml);
                }
                Add("xl/workbook.xml", $"<workbook xmlns='{ns}' xmlns:r='urn:rel'><sheets><sheet name='S' r:id='s'/></sheets></workbook>");
                Add("xl/_rels/workbook.xml.rels", "<Relationships><R Id='s' Type='t/worksheet' Target='s.xml'/><R Id='chain' Type='t/calcChain' Target='calcChain.xml'/></Relationships>");
                Add("xl/calcChain.xml", "<calcChain/>");
                Add("[Content_Types].xml", "<Types><Override PartName='/xl/calcChain.xml'/></Types>");
                Add("xl/s.xml", $"<worksheet xmlns='{ns}'><sheetData><row r='1'><c r='A1'><v>2</v></c><c r='B1' s='4'><f>A1+1</f><v>3</v></c><c r='C1'><f>OTHER(A1)</f><v>41</v></c><c r='D1'><f t='shared' si='1'>A1</f><v>2</v></c></row></sheetData></worksheet>");
            }
            var book = new WorkbookEdits(path);
            Assert.Equal("3", book.Display("S", "B1"));
            Assert.False(book.CanEditFormula("S", "C1"));
            Assert.False(book.CanEditFormula("S", "D1"));
            Assert.Throws<InvalidOperationException>(() => book.SetFormula("S", "C1", "=1"));
            Assert.Throws<InvalidDataException>(() => book.SetFormula("S", "B1", "=1/0+"));
            Assert.Throws<InvalidDataException>(() => book.SetFormula("S", "B1", "=SUM(A1:XFD99)"));
            Assert.Equal(0, book.Count);
            book.Set("S", "A2", "6", true);
            book.Set("S", "A3", "=text", false);
            book.SetFormula("S", "B1", "=sum($a$1:A4,2*3)");
            book.SetFormula("S", "B2", "=AVERAGE(A1:A4)+MIN(A1:A4)+MAX(A1:A4)+COUNT(A1:A4)");
            book.SetFormula("S", "B3", "=-(B1+B2)/2");
            var summary = book.SelectionSummary("S", [new(1, 1), new(1, 2), new(3, 1), new(4, 1)]);
            Assert.Equal("选中 4 格 · 数值 2 · 合计 16 · 平均 8 · 最小 2 · 最大 14", summary);
            book.SetFormula("S", "P1", "=100000000000000+0.25");
            book.Set("S", "P2", "-100000000000000", true);
            Assert.Contains($"合计 {0.25:G15}", book.SelectionSummary("S", [new(1, 16), new(2, 16)]));
            book.SetFormula("S", "P3", "=SUM(Z1:Z50000)");
            Assert.Contains("暂停统计", book.SelectionSummary("S", [new(1, 16), new(3, 16)]));
            book.Undo();
            Assert.Throws<InvalidOperationException>(() => book.ClearContents("S", [new(1, 1), new(1, 2)]));
            Assert.Equal("2", book.Get("S", "A1").Value);
            book.ClearContents("S", [new(1, 1), new(2, 1)]);
            Assert.Equal("6", book.Display("S", "B1"));
            book.Undo();
            Assert.Equal("6", book.Get("S", "A2").Value);
            book.SetFormula("S", "R1", "=A1+1");
            book.FillSelection("S", [new(1, 18), new(2, 18), new(3, 18)], false);
            Assert.Equal("7", book.Display("S", "R2"));
            book.Undo();
            Assert.Empty(book.Get("S", "R3").Value);
            book.FillSelection("S", [new(1, 18), new(1, 19)], true);
            Assert.Equal("=B1+1", book.Get("S", "S1").Value);
            Assert.Throws<InvalidDataException>(() => book.FillSelection("S", [new(1, 18), new(2, 19)], true));
            book.Set("S", "Z500", "Hello", false);
            book.Set("S", "AA501", "hello!", false);
            Assert.Equal("Z500", book.FindNext("S", "hello", new(1, 1))?.ToString());
            Assert.Equal("AA501", book.FindNext("S", "hello", new(1, 1), previous: true)?.ToString());
            Assert.Equal("Z500", book.FindNext("S", "hello", new(501, 27), exact: true)?.ToString());
            Assert.Null(book.FindNext("S", "hello", new(1, 1), exact: true, matchCase: true));
            Assert.Equal("B1", book.FindNext("S", "=sum", new(1, 1))?.ToString());
            Assert.Null(book.FindNext("S", "=sum", new(1, 1), formulas: false));
            Assert.Equal(1, book.ReplaceText("S", "hello", "x", only: new(500, 26)));
            Assert.Equal("x", book.Get("S", "Z500").Value);
            book.Undo();
            Assert.Equal(2, book.ReplaceText("S", "hello", "=1+1"));
            Assert.Empty(book.Get("S", "Z500").Locked);
            Assert.Equal("=1+1!", book.Get("S", "AA501").Value);
            book.Undo();
            Assert.Equal("Hello", book.Get("S", "Z500").Value);
            Assert.Equal(0, book.ReplaceText("S", "SUM", "x"));
            Assert.Equal(0, book.ReplaceText("S", "2", "x", exact: true));
            Assert.Throws<InvalidDataException>(() => book.ReplaceText("S", "hello", new string('x', 32767)));
            Assert.Equal("Hello", book.Get("S", "Z500").Value);
            Assert.Equal("14", book.Display("S", "B1"));
            Assert.Equal("14", book.Display("S", "B2"));
            Assert.Equal("-14", book.Display("S", "B3"));
            book.Set("S", "A1", "4", true);
            Assert.Equal("-16.5", book.Display("S", "B3"));
            book.Undo();
            Assert.Equal("-14", book.Display("S", "B3"));
            book.Redo();
            book.SetFormula("S", "E1", "=E2");
            book.SetFormula("S", "E2", "=E1");
            Assert.Equal("#CYCLE!", book.Display("S", "E1"));
            book.SetFormula("S", "E2", "=1/0");
            Assert.Equal("#DIV/0!", book.Display("S", "E1"));
            book.SetFormula("S", "E2", "");
            book.SetFormula("S", "M3", "=" + string.Join("+", Enumerable.Repeat("IFERROR(A3,0)", 40)));
            Assert.Equal("0", book.Display("S", "M3"));
            book.SetFormula("S", "L1", "=IFERROR(SUM(1/0,2)+3,IFERROR(6/0,17))");
            Assert.Equal("17", book.Display("S", "L1"));
            book.SetFormula("S", "L2", "=IFERROR(6/M2,L1)");
            Assert.Equal("17", book.Display("S", "L2"));
            book.Set("S", "M2", "2", true);
            Assert.Equal("3", book.Display("S", "L2"));
            book.SetFormula("S", "L3", "=IFERROR(1,L3)");
            Assert.Equal("1", book.Display("S", "L3"));
            book.SetFormula("S", "L4", "=IFERROR(L4,0)");
            Assert.Equal("#CYCLE!", book.Display("S", "L4"));
            Assert.Throws<InvalidDataException>(() => book.SetFormula("S", "L3", "=IFERROR(1,2+)"));
            book.SetFormula("S", "H2", "=SUM(A1:A2,$A1,A$1,$A$1,1E2)");
            book.Fill("S", new(2, 8), new(2, 8), new(3, 8));
            Assert.Equal("=SUM(A2:A3,$A2,A$1,$A$1,1E2)", book.Get("S", "H3").Value);
            book.Undo();
            Assert.Empty(book.Get("S", "H3").Value);
            book.Redo();
            book.Fill("S", new(2, 8), new(2, 8), new(2, 9));
            Assert.Equal("=SUM(B1:B2,$A1,B$1,$A$1,1E2)", book.Get("S", "I2").Value);
            Assert.Throws<InvalidDataException>(() => book.Fill("S", new(2, 8), new(2, 8), new(1, 8)));
            Assert.Empty(book.Get("S", "H1").Value);
            Assert.Equal("0", book.Display("S", "E1"));
            book.Save();
            var copy = new WorkbookEdits(path);
            Assert.Equal("17", copy.Display("S", "L1"));
            Assert.Equal("120", copy.Display("S", "H3"));
            Assert.Equal("-16.5", copy.Display("S", "B3"));
            Assert.Equal("=SUM($A$1:A4,2*3)", copy.Get("S", "B1").Value);
            Assert.Empty(copy.Get("S", "A3").Locked);
            using (var zip = ZipFile.OpenRead(path))
            {
                Assert.Null(zip.GetEntry("xl/calcChain.xml"));
                using var stream = zip.GetEntry("xl/s.xml")!.Open();
                var map = XDocument.Load(stream).Descendants(ns + "c").ToDictionary(c => (string)c.Attribute("r")!);
                Assert.Equal("4", (string?)map["B1"].Attribute("s"));
                Assert.Equal("-16.5", map["B3"].Element(ns + "v")!.Value);
                Assert.Equal("41", map["C1"].Element(ns + "v")!.Value);
                Assert.Equal("shared", (string?)map["D1"].Element(ns + "f")!.Attribute("t"));
            }
            copy.ClearContents("S", [new(3, 1), new(2, 13)]);
            copy.SetFormula("S", "B1", "");
            copy.Save();
            var cleared = new WorkbookEdits(path);
            Assert.Empty(cleared.Get("S", "B1").Locked);
            Assert.Empty(cleared.Get("S", "A3").Value);
            Assert.Equal("-8.5", cleared.Display("S", "B3"));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void ConditionsRoundAndRecalculateAcrossHistoryAndSave()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "conditions.xlsx");
            const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                void Add(string name, string xml)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(xml);
                }
                Add("xl/workbook.xml", $"<workbook xmlns='{ns}' xmlns:r='urn:rel'><sheets><sheet name='S' r:id='s'/></sheets></workbook>");
                Add("xl/_rels/workbook.xml.rels", "<Relationships><R Id='s' Type='t/worksheet' Target='s.xml'/></Relationships>");
                Add("xl/s.xml", $"<worksheet xmlns='{ns}'><sheetData/></worksheet>");
            }
            var book = new WorkbookEdits(path);
            book.Set("S", "A1", "60", true);
            book.Set("S", "A2", "59", true);
            book.Set("S", "A3", "95", true);
            book.Set("S", "B1", "10", true);
            book.Set("S", "B2", "30", true);
            book.Set("S", "B3", "15", true);
            void Check(string key, string formula, string expected)
            {
                book.SetFormula("S", key, formula);
                Assert.Equal(expected, book.Display("S", key));
            }
            Check("C1", "=COUNTIF($A$1:A4,\">=60\")", "2");
            Check("C2", "=SUMIF(A1:A4,\">=60\",B1:B4)", "25");
            Check("C3", "=IF(C1<>0,ROUND(C2/C1,0),1/0)", "13");
            Check("D1", "=IF(0,IF(1,D1,1/0),ROUND(-1.005,2))", "-1.01");
            Check("D2", "=ROUND(-125,-1)", "-130");
            Check("D3", "=IF(A1=60,IF(A2<60,1,0),0)", "1");
            Check("D4", "=COUNTIF(A1:A3,A2)", "1");
            Check("D5", "=SUMIF(A1:A3,\"<60\")", "59");
            Check("D6", "=IF(1,1/0,0)", "#DIV/0!");
            Check("D7", "=IF(0,D7,42)", "42");
            Check("E1", "=ROUND(1/3,15)*1E15-333333333333333", "0");
            Check("E2", "=ROUND(0.00000125,7)*1E7", "13");
            Check("E3", "=ROUND(5,-1)", "10");
            Check("E4", "=ROUND(1/3,17)-1/3", "0");
            Check("D8", "=IF(1,D8,42)", "#CYCLE!");
            Assert.Throws<InvalidDataException>(() => book.SetFormula("S", "D1", "=IF(1,1,2+)"));
            Assert.Throws<InvalidDataException>(() => book.SetFormula("S", "D1", "=SUMIF(A1:A2,1,B1:B3)"));
            book.Set("S", "J1", "Ab一班", false);
            book.Set("S", "J2", "ab二班", false);
            book.Set("S", "J3", "ab*", false);
            Check("K1", "=COUNTIF(J1:J3,\"aB?班\")", "2");
            Check("K2", "=SUMIF(J1:J3,\"*班\",B1:B3)", "40");
            Check("K3", "=COUNTIF(J1:J3,\"ab~*\")", "1");
            Check("K4", "=COUNTIF(J1:J3,\"<>ab*\")", "0");
            Check("K5", "=COUNTIF(J1:J4,\"\")", "1");
            Check("K6", "=COUNTIF(J1:J4,\"*\")", "3");
            Check("K7", "=COUNTIF(J1:J3,\"ab二班\")", "1");
            Assert.Equal("-1.01", book.Display("S", "D1"));
            book.Set("S", "A2", "61", true);
            Assert.Equal("18", book.Display("S", "C3"));
            book.Undo();
            Assert.Equal("13", book.Display("S", "C3"));
            book.Redo();
            book.Save();
            var copy = new WorkbookEdits(path);
            Assert.Equal("=COUNTIF(J1:J3,\"aB?班\")", copy.Get("S", "K1").Value);
            Assert.Equal("40", copy.Display("S", "K2"));
            Assert.Equal("18", copy.Display("S", "C3"));
            Assert.Equal("=COUNTIF($A$1:A4,\">=60\")", copy.Get("S", "C1").Value);
            using var archive = ZipFile.OpenRead(path);
            using var stream = archive.GetEntry("xl/s.xml")!.Open();
            XNamespace n = ns;
            var node = XDocument.Load(stream).Descendants(n + "c").Single(c => (string?)c.Attribute("r") == "C3");
            Assert.Equal("18", node.Element(n + "v")!.Value);

            // Every row matches and only the very last sum cell is non-blank.
            book.Set("S", "F1", "1", true);
            book.Fill("S", new(1, 6), new(1, 6), new(50000, 6));
            book.Set("S", "G50000", "73", true);
            Check("H1", "=SUMIF(F1:F50000,F1,G1:G50000)", "73");
            Assert.Throws<InvalidDataException>(() => book.SetFormula("S", "H1", "=SUMIF(F1:F50001,1)"));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void CrossSheetReferencesUpdateStoredResults()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "merge.xlsx");
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                void Add(string name, string xml)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(xml);
                }
                Add("xl/workbook.xml", $"<workbook xmlns='{ns}' xmlns:r='urn:rel'><sheets><sheet name='A' r:id='a'/><sheet name='期中 &apos;1&apos;' r:id='b'/></sheets></workbook>");
                Add("xl/_rels/workbook.xml.rels", "<Relationships><R Id='a' Type='t/worksheet' Target='a.xml'/><R Id='b' Type='t/worksheet' Target='b.xml'/></Relationships>");
                Add("xl/a.xml", $"<worksheet xmlns='{ns}'><sheetData/></worksheet>");
                Add("xl/b.xml", $"<worksheet xmlns='{ns}'><sheetData/></worksheet>");
            }
            const string other = "期中 '1'";
            var book = new WorkbookEdits(path);
            var destination = book.NavigationTarget("A", "'期中 ''1'''!D5:B2");
            Assert.Equal(other, destination.Sheet);
            Assert.Equal("B2", destination.Start.ToString());
            Assert.Equal("D5", destination.End.ToString());
            Assert.Equal("A", book.NavigationTarget(other, "a!C3").Sheet);
            Assert.Equal(other, book.NavigationTarget(other, "C3").Sheet);
            Assert.Throws<InvalidDataException>(() => book.NavigationTarget("A", "missing!A1"));
            book.Set(other, "A1", "10", true);
            book.Set(other, "A2", "20", true);
            book.Set(other, "B1", "一班", false);
            book.SetFormula("A", "A1", "=SUM('期中 ''1'''!A1:A2)");
            book.SetFormula("A", "B1", "=SUMIF('期中 ''1'''!B1:B2,\"一班\",'期中 ''1'''!A1:A2)");
            book.SetFormula(other, "C1", "=a!A1+A1");
            Assert.Equal("40", book.Display(other, "C1"));
            book.SetFormula(other, "G1", "=SUM(A!A1:a!B1)+COUNTIF(a!A1:A!B1,10)");
            book.Fill(other, new(1, 7), new(1, 7), new(2, 7));
            Assert.Equal("=SUM(A!A2:a!B2)+COUNTIF(a!A2:A!B2,10)", book.Get(other, "G2").Value);
            Assert.Equal("0", book.Display(other, "G2"));
            Assert.Equal("10", book.Display("A", "B1"));
            book.SetFormula("A", "D1", "='期中 ''1'''!A1");
            book.Fill("A", new(1, 4), new(1, 4), new(2, 4));
            Assert.Equal("20", book.Display("A", "D2"));
            Assert.Throws<InvalidDataException>(() => book.SetFormula("A", "D1", "=Missing!A1"));
            book.SetFormula("A", "E1", "='期中 ''1'''!E1");
            book.SetFormula(other, "E1", "=A!E1");
            Assert.Equal("#CYCLE!", book.Display("A", "E1"));
            book.Undo();
            book.Undo();
            book.Save();
            var copy = new WorkbookEdits(path);
            copy.Set(other, "A1", "15", true);
            Assert.Equal("50", copy.Display(other, "C1"));
            copy.Save();
            using var archive = ZipFile.OpenRead(path);
            using var stream = archive.GetEntry("xl/a.xml")!.Open();
            var map = XDocument.Load(stream).Descendants(ns + "c").ToDictionary(c => (string)c.Attribute("r")!);
            Assert.Equal("35", map["A1"].Element(ns + "v")!.Value);
            Assert.Equal("15", map["B1"].Element(ns + "v")!.Value);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void FormulaReferenceCycleSkipsNamesCriteriaAndExponents()
    {
        const string source = "=SUM('A1'!B2:C3,1E2,COUNTIF(D1:D9,\"A1\"))";
        int start = source.IndexOf("B2", StringComparison.Ordinal);
        var draft = source;
        int length = 0;
        foreach (var expected in new[] { "$B$2", "B$2", "$B2", "B2" })
        {
            var edit = WorkbookEdits.CycleReference(draft, start, length) ?? throw new InvalidOperationException();
            Assert.Equal(expected, edit.Text.Substring(edit.Start, edit.Length));
            draft = edit.Text;
            length = edit.Length;
        }
        Assert.Equal(source, draft);
        Assert.Null(WorkbookEdits.CycleReference(source, source.IndexOf("A1", StringComparison.Ordinal), 2));
        Assert.Null(WorkbookEdits.CycleReference(source, source.LastIndexOf("A1", StringComparison.Ordinal), 2));
        Assert.Null(WorkbookEdits.CycleReference(source, source.IndexOf("E2", StringComparison.Ordinal), 2));
        Assert.Null(WorkbookEdits.CycleReference("=S1!A1", 1, 2));
        Assert.Null(WorkbookEdits.CycleReference("=XFE1", 5, 0));
        Assert.Equal("=SUM($A$1", WorkbookEdits.CycleReference("=SUM(A1", 7, 0)?.Text);
    }

    [Fact]
    public void SelectAcrossInitialGridBounds()
    {
        var (a, b) = WorkbookEdits.ParseSelection(" ag201 : AF199 ");
        Assert.Equal("AF199", a.ToString());
        Assert.Equal("AG201", b.ToString());
        Assert.Throws<InvalidDataException>(() => WorkbookEdits.ParseSelection("A1:A5001"));
        Assert.Throws<InvalidDataException>(() => WorkbookEdits.ParseSelection("A1:XFD1"));
        Assert.Throws<InvalidDataException>(() => WorkbookEdits.ParseSelection("A1:B2:C3"));
    }

    [Theory]
    [InlineData("-00123", false)]
    [InlineData("+00123", false)]
    [InlineData("-0.25", true)]
    [InlineData("+12", true)]
    public void SignedIdentifiersKeepPadding(string value, bool numeric) =>
        Assert.Equal(numeric, WorkbookEdits.IsNumber(value));

    [Fact]
    public async Task InheritedStylesAndSignedCodesSurviveFormatting()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "styles.xlsx");
            const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                void Add(string name, string xml)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(xml);
                }
                Add("xl/workbook.xml", $"<workbook xmlns='{ns}' xmlns:r='urn:rel'><sheets><sheet name='A' r:id='a'/></sheets></workbook>");
                Add("xl/_rels/workbook.xml.rels", "<Relationships><R Id='a' Type='t/worksheet' Target='a.xml'/></Relationships>");
                Add("xl/a.xml", $"<worksheet xmlns='{ns}'><sheetFormatPr defaultRowHeight='15' defaultColWidth='9.5'/><cols><col min='1' max='2' style='1'/></cols><sheetData><row r='1'><c r='A1'><v>0.25</v></c><c r='G1'><v>1e-30</v></c></row><row r='2' s='2' customFormat='1'><c r='A2' s='0'/><c r='G2'><v>2e-30</v></c></row></sheetData></worksheet>");
                Add("xl/styles.xml", $"<styleSheet xmlns='{ns}'><fonts count='1'><font/></fonts><borders count='1'><border><bottom style='double'/></border></borders><cellXfs count='3'><xf numFmtId='0'/><xf numFmtId='9'/><xf numFmtId='14'/></cellXfs></styleSheet>");
            }
            var book = new WorkbookEdits(path);
            await book.PasteAsync("A", "C1", "-00123\t+00123");
            book.Format("A", ["A1", "B1", "A2", "B2"], new(Bold: true));
            await book.PasteAsync("A", "F1", "2\n5");
            book.Fill("A", new(1, 6), new(2, 6), new(5, 6));
            Assert.Equal("14", book.Get("A", "F5").Value);
            book.Undo();
            Assert.Empty(book.Get("A", "F3").Value);
            book.Redo();
            book.Resize("A", true, [1], 27.5);
            book.Resize("A", false, [8], 33);
            book.Undo();
            Assert.Equal(15d, book.Dimension("A", false, 8));
            book.Redo();
            Assert.Equal(9.5, book.Dimension("A", true, 2));
            book.Fill("A", new(1, 7), new(2, 7), new(3, 7));
            Assert.Equal("3E-30", book.Get("A", "G3").Value);
            book.Format("A", ["F3"], new(Family: "Arial", Align: "right", Border: true));
            book.Save();
            var copy = new WorkbookEdits(path);
            Assert.Equal(27.5, copy.Dimension("A", true, 1));
            Assert.Equal(33d, copy.Dimension("A", false, 8));
            Assert.Equal("14", copy.Get("A", "F5").Value);
            var look = copy.Look("A", "F3");
            Assert.Equal("Arial", look.Family);
            Assert.Equal("right", look.Align);
            Assert.True(look.Border);
            Assert.False(copy.Get("A", "C1").Numeric);
            Assert.Equal("+00123", copy.Get("A", "D1").Value);
            using var zipRead = ZipFile.OpenRead(path);
            using var styles = zipRead.GetEntry("xl/styles.xml")!.Open();
            XNamespace n = ns;
            var xmlStyles = XDocument.Load(styles);
            Assert.Equal(new[] { "left", "right", "top", "bottom" },
                xmlStyles.Descendants(n + "border").Last().Elements().Select(e => e.Name.LocalName));
            var formats = xmlStyles.Descendants(n + "xf").ToArray();
            using var sheet = zipRead.GetEntry("xl/a.xml")!.Open();
            var cells = XDocument.Load(sheet).Descendants(n + "c").ToDictionary(c => (string)c.Attribute("r")!);
            int Format(string id) => (int)formats[(int)cells[id].Attribute("s")!].Attribute("numFmtId")!;
            Assert.Equal(9, Format("A1"));
            Assert.Equal(9, Format("B1"));
            Assert.Equal(0, Format("A2"));
            Assert.Equal(14, Format("B2"));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task FormulaAndProtectionSurviveSaveAndConflict()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "book.xlsx");
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                void Add(string name, string xml)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(xml);
                }
                Add("xl/workbook.xml", $"<workbook xmlns='{ns}' xmlns:r='urn:rel'><sheets><sheet name='A' r:id='a'/><sheet name='B' r:id='b'/></sheets></workbook>");
                Add("xl/_rels/workbook.xml.rels", "<Relationships><R Id='a' Type='t/worksheet' Target='a.xml'/><R Id='b' Type='t/worksheet' Target='b.xml'/></Relationships>");
                var data = "<sheetData><row><c r='A1' s='3'><v>42</v></c><c r='B1'><f>A1+1</f><v>43</v></c></row></sheetData>";
                Add("xl/a.xml", $"<worksheet xmlns='{ns}'>{data}</worksheet>");
                Add("xl/b.xml", $"<worksheet xmlns='{ns}'>{data}<sheetProtection sheet='1'/></worksheet>");
                Add("xl/styles.xml", "unchanged");
            }
            var book = new WorkbookEdits(path);
            Assert.Throws<InvalidOperationException>(() => book.Resize("B", false, [1], 30));
            Assert.Throws<InvalidOperationException>(() => book.Fill("A", new(1, 4), new(1, 4), new(1, 1)));
            Assert.Throws<InvalidOperationException>(() => book.Merge("B", new(3, 1), new(3, 2)));
            Assert.Throws<InvalidOperationException>(() => book.Merge("A", new(1, 1), new(1, 2)));
            Assert.Throws<InvalidOperationException>(() => book.SetFormula("B", "B1", "=1"));
            var stale = new WorkbookEdits(path);
            Assert.Throws<InvalidOperationException>(() => book.Set("A", "B1", "45", true));
            Assert.Throws<InvalidOperationException>(() => book.Set("B", "A1", "45", true));
            await Assert.ThrowsAsync<InvalidOperationException>(() => book.PasteAsync("A", "A1", "1\t2"));
            Assert.Equal(0, book.Count);
            Assert.Throws<InvalidOperationException>(() => book.Set("B", "X99", "no", false));
            await book.PasteAsync("A", "C3", "001\t2\n3\t4");
            Assert.False(book.Get("A", "C3").Numeric);
            Assert.True(book.Get("A", "D4").Numeric);
            book.Undo();
            Assert.Equal(0, book.Count);
            book.Redo();
            Assert.Equal("4", book.Get("A", "D4").Value);
            book.Set("A", "A1", "=literal _x0041_ _x005F_", false);
            book.Save();
            stale.Set("A", "A1", "55", true);
            Assert.Throws<IOException>(() => stale.Save());
            var copy = new WorkbookEdits(path);
            Assert.Equal("=literal _x0041_ _x005F_", copy.Cells("A").First().Value);
            Assert.Equal("001", copy.Get("A", "C3").Value);
            Assert.Equal("4", copy.Get("A", "D4").Value);
            using var archive = ZipFile.OpenRead(path);
            using var stream = archive.GetEntry("xl/a.xml")!.Open();
            var xml = XDocument.Load(stream);
            Assert.Equal("3", (string?)xml.Descendants(ns + "c").First().Attribute("s"));
            Assert.Equal("=literal _x005F_x0041_ _x005F_x005F_", xml.Descendants(ns + "t").First().Value);
            Assert.Equal("A1+1", xml.Descendants(ns + "f").Single().Value);
            using var styles = new StreamReader(archive.GetEntry("xl/styles.xml")!.Open());
            Assert.Equal("unchanged", styles.ReadToEnd());
        }
        finally { root.Delete(true); }
    }
}
