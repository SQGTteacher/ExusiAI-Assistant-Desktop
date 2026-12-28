using System.IO.Compression;
using System.Xml.Linq;
using ExusiAI.FileViewer.Core;

namespace ExusiAI.FileViewer.Core.Tests;

public sealed class WorkbookEditsTests
{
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
