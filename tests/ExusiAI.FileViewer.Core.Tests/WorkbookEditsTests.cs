using System.IO.Compression;
using System.Xml.Linq;
using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class WorkbookEditsTests
{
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
