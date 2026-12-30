using System.IO.Compression;
using System.Text;
using Benson.Core.Brain;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public class OfficeTextTests
{
    private static byte[] Zip(params (string Name, string Text)[] parts)
    {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in parts)
                using (var to = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false))) to.Write(text);
        return file.ToArray();
    }

    private static string Read(params (string Name, string Text)[] parts) => OfficeText.Read(Zip(parts), 100_000) ?? "(cannot be read)";

    private static string Lines(params string[] lines) => string.Join('\n', lines);

    private static string Relations(params (string Id, string Target)[] all) =>
        $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">{string.Concat(all.Select(r => $"""<Relationship Id="{r.Id}" Type="x" Target="{r.Target}"/>"""))}</Relationships>""";

    private const string Word = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"";

    private static (string, string) Document(string body) => ("word/document.xml", $"<w:document {Word}><w:body>{body}</w:body></w:document>");

    [Test]
    public void AWordFile_IsReadParagraphByParagraph_AndATableRowByRow()
    {
        string text = Read(Document("""
            <w:p><w:pPr><w:tabs><w:tab w:val="left" w:pos="720"/></w:tabs></w:pPr><w:r><w:t>Dear </w:t></w:r><w:r><w:t>Ana,</w:t></w:r></w:p>
            <w:p><w:r><w:t>the total is</w:t><w:tab/><w:t>12 &amp; more</w:t><w:br/><w:t>as agreed</w:t></w:r></w:p>
            <w:tbl><w:tr><w:tc><w:p><w:r><w:t>Item</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Price</w:t></w:r></w:p></w:tc></w:tr>
            <w:tr><w:tc><w:p><w:r><w:t>Pens</w:t></w:r></w:p><w:p><w:r><w:t>(blue)</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>3</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
            <w:p><mc:AlternateContent><mc:Choice><w:r><w:t>Once</w:t></w:r></mc:Choice><mc:Fallback><w:r><w:t>Once</w:t></w:r></mc:Fallback></mc:AlternateContent></w:p>
            """));

        Assert.That(text, Is.EqualTo(Lines("Dear Ana,", "the total is\t12 & more", "as agreed", "Item\tPrice", "Pens (blue)\t3", "Once")));
    }

    [Test]
    public void Slides_AreReadInTheOrderTheyAreShown()
    {
        const string names = "xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
        static string Slide(string text) => $"<p:sld {names}><p:txBody><a:p><a:r><a:t>{text}</a:t></a:r></a:p></p:txBody></p:sld>";

        string text = Read(
            ("ppt/presentation.xml", $"""<p:presentation {names}><p:sldIdLst><p:sldId id="256" r:id="rId7"/><p:sldId id="257" r:id="rId3"/></p:sldIdLst></p:presentation>"""),
            ("ppt/_rels/presentation.xml.rels", Relations(("rId3", "slides/slide1.xml"), ("rId7", "/ppt/slides/slide2.xml"))),
            ("ppt/slides/slide1.xml", Slide("Thank you")), ("ppt/slides/slide2.xml", Slide("Welcome")));

        Assert.That(text, Is.EqualTo(Lines("[Slide 1]", "Welcome", "", "[Slide 2]", "Thank you")));
    }

    [Test]
    public void AWorkbook_SaysWhatTheUserSees_AndWhere()
    {
        const string main = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";

        string text = Read(
            ("xl/workbook.xml", $"""<workbook {main}><sheets><sheet name="Trips" sheetId="1" r:id="rId1"/><sheet name="Empty" sheetId="2" r:id="rId2"/></sheets></workbook>"""),
            ("xl/_rels/workbook.xml.rels", Relations(("rId1", "worksheets/sheet1.xml"), ("rId2", "worksheets/sheet2.xml"))),
            ("xl/sharedStrings.xml", $"<sst {main}><si><t>City</t></si><si><r><t>New </t></r><r><t>York</t></r><rPh><t>no</t></rPh></si><si/></sst>"),
            ("xl/styles.xml", $"""<styleSheet {main}><numFmts><numFmt numFmtId="164" formatCode="dd\.mm\.yyyy"/><numFmt numFmtId="165" formatCode="0.00 &quot;days&quot;"/></numFmts><cellStyleXfs><xf numFmtId="14"/></cellStyleXfs><cellXfs><xf numFmtId="0"/><xf numFmtId="14"/><xf numFmtId="164"/><xf numFmtId="165"/><xf numFmtId="22"/></cellXfs></styleSheet>"""),
            ("xl/worksheets/sheet1.xml", $"""
                <worksheet {main}><sheetData>
                <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="inlineStr"><is><t>Day</t></is></c><c r="D1" t="str"><f>A1</f><v>Long</v></c></row>
                <row r="2"/>
                <row r="4"><c r="A4" t="s"><v>1</v></c><c r="B4" s="1"><v>46380</v></c><c r="C4" s="2"><v>46381</v></c><c r="D4" s="3"><v>12.5</v></c><c r="E4" t="b"><v>1</v></c><c r="F4" s="4"><v>46380.5</v></c><c r="G4" s="1"/></row>
                </sheetData></worksheet>
                """),
            ("xl/worksheets/sheet2.xml", $"<worksheet {main}><sheetData/></worksheet>"));

        Assert.That(text, Is.EqualTo(Lines("[Trips]", "1\tCity\tDay\t\tLong", "4\tNew York\t2026-12-24\t2026-12-25\t12.50 days\tTRUE\t2026-12-24 12:00:00", "", "[Empty]")));
    }

    [TestCase("0.0910384615384615", "0.00%", "9.10%")]
    [TestCase("1234.5", "#,##0.00", "1,234.50")]
    [TestCase("1234.5", "[$€-407]\\ #,##0.00;[Red]-[$€-407]\\ #,##0.00", "€ 1,234.50")]
    [TestCase("-1234.5", "[$€-407]\\ #,##0.00;[Red]-[$€-407]\\ #,##0.00", "-€ 1,234.50")]
    [TestCase("-7", "_(* #,##0_);_(* \\(#,##0\\);_(* \"-\"??_);_(@_)", "(7)", Description = "what Excel calls accounting")]
    [TestCase("0", "_(* #,##0_);_(* \\(#,##0\\);_(* \"-\"??_);_(@_)", "-")]
    [TestCase("-7", "#,##0_);\\(#,##0\\)", "(7)")]
    [TestCase("7", "000", "007")]
    [TestCase("0.5", "# ?/?", "0.5")]
    [TestCase("0.30000000000000004", "General", "0.3")]
    [TestCase("4532015112830366", "General", "4532015112830366", Description = "a long whole number is often a name for something")]
    [TestCase("0.0000123", "General", "1.23E-05")]
    [TestCase("12", "0\" o'clock\"", "12 o'clock")]
    [TestCase("n/a", "0.00", "n/a")]
    public void ANumberInAWorkbook_ReadsTheWayTheSheetShowsIt(string kept, string format, string shown)
    {
        const string main = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
        string code = System.Security.SecurityElement.Escape(format);

        string text = Read(
            ("xl/workbook.xml", $"""<workbook {main}><sheets><sheet name="S" sheetId="1" r:id="rId1"/></sheets></workbook>"""),
            ("xl/_rels/workbook.xml.rels", Relations(("rId1", "worksheets/sheet1.xml"))),
            ("xl/styles.xml", $"""<styleSheet {main}><numFmts><numFmt numFmtId="164" formatCode="{code}"/></numFmts><cellXfs><xf numFmtId="0"/><xf numFmtId="164"/></cellXfs></styleSheet>"""),
            ("xl/worksheets/sheet1.xml", $"""<worksheet {main}><sheetData><row r="1"><c r="A1" s="1"><v>{kept}</v></c></row></sheetData></worksheet>"""));

        Assert.That(text, Is.EqualTo(Lines("[S]", $"1\t{shown}")));
    }

    [TestCase(9, "0.25", "25%")]
    [TestCase(10, "0.25", "25.00%")]
    [TestCase(4, "1234", "1,234.00")]
    [TestCase(44, "1234", "1,234.00")]
    [TestCase(14, "46380", "2026-12-24")]
    [TestCase(0, "2.5", "2.5")]
    public void TheFormatsExcelKnowsByNumber_AreKnownHereToo(int format, string kept, string shown)
    {
        const string main = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";

        string text = Read(
            ("xl/workbook.xml", $"""<workbook {main}><sheets><sheet name="S" sheetId="1" r:id="rId1"/></sheets></workbook>"""),
            ("xl/_rels/workbook.xml.rels", Relations(("rId1", "worksheets/sheet1.xml"))),
            ("xl/styles.xml", $"""<styleSheet {main}><cellXfs><xf numFmtId="{format}"/></cellXfs></styleSheet>"""),
            ("xl/worksheets/sheet1.xml", $"""<worksheet {main}><sheetData><row r="1"><c r="A1" s="0"><v>{kept}</v></c></row></sheetData></worksheet>"""));

        Assert.That(text, Is.EqualTo(Lines("[S]", $"1\t{shown}")));
    }

    private const string Open = "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\"";

    private static (string, string) Content(string body) => ("content.xml", $"<office:document-content {Open}><office:body>{body}</office:body></office:document-content>");

    [Test]
    public void AnOpenDocumentText_IsReadWithoutItsNotesToTheSide()
    {
        string text = Read(Content("""
            <office:text>
            <text:h>Report</text:h>
            <text:p>Sales<text:s text:c="2"/>rose <text:span>by <text:span>4%</text:span></text:span><office:annotation><text:p>Is that so?</text:p></office:annotation><text:tab/>again<text:line-break/>and again</text:p>
            <text:p/>
            <table:table table:name="Table1"><table:table-row><table:table-cell><text:p>North</text:p></table:table-cell><table:table-cell><text:p>7</text:p></table:table-cell></table:table-row></table:table>
            </office:text>
            """));

        Assert.That(text, Is.EqualTo(Lines("Report", "Sales  rose by 4%\tagain", "and again", "North\t7")));
    }

    [Test]
    public void AnOpenDocumentSheet_DoesNotWriteItsEmptyRowsAndCellsOut()
    {
        string text = Read(Content("""
            <office:spreadsheet><table:table table:name="Sheet1">
            <table:table-row><table:table-cell><text:p>Name</text:p></table:table-cell><table:table-cell table:number-columns-repeated="2"><text:p>x</text:p></table:table-cell><table:table-cell table:number-columns-repeated="16000"/></table:table-row>
            <table:table-row table:number-rows-repeated="3"><table:table-cell table:number-columns-repeated="16384"/></table:table-row>
            <table:table-row><table:table-cell/><table:table-cell><text:p>7</text:p></table:table-cell></table:table-row>
            <table:table-row table:number-rows-repeated="1048570"><table:table-cell table:number-columns-repeated="16384"/></table:table-row>
            </table:table></office:spreadsheet>
            """));

        Assert.That(text, Is.EqualTo(Lines("[Sheet1]", "1\tName\tx\tx", "5\t\t7")));
    }

    [Test]
    public void AnOpenDocumentPresentation_IsReadSlideBySlide() =>
        Assert.That(Read(Content("""<office:presentation><draw:page draw:name="page1"><text:p>Hello</text:p></draw:page><draw:page draw:name="page2"><text:p>Bye</text:p></draw:page></office:presentation>""")),
            Is.EqualTo(Lines("[Slide 1]", "Hello", "", "[Slide 2]", "Bye")));

    [Test, CancelAfter(20_000)]
    public void WhatCannotBeRead_IsNoReasonToFail()
    {
        Assert.That(OfficeText.Read("no zip at all"u8.ToArray(), 1000), Is.Null);
        Assert.That(OfficeText.Read(Zip(("readme.txt", "hello")), 1000), Is.Null);
        Assert.That(OfficeText.Read(Zip(("word/document.xml", "<w:document")), 1000), Is.Null);
        Assert.That(OfficeText.Read(Zip(("word/document.xml", """<!DOCTYPE d [<!ENTITY x SYSTEM "file:///etc/passwd">]><d>&x;</d>""")), 1000), Is.Null, "nothing outside the file is read");
        Assert.That(OfficeText.Read(Zip(("word/document.xml", $"<d><t>{new string('a', 60_000_000)}</t></d>")), 1000), Is.Null, "a small file that unpacks to a huge one");
    }

    [Test]
    public async Task ReadingADocument_HidesSecretsAndSaysWhenItWasCut()
    {
        string path = Path.Combine(Path.GetTempPath(), $"benson-office-{Guid.NewGuid():N}.docx");
        await File.WriteAllBytesAsync(path, Zip(Document("<w:p><w:r><w:t>Pay with 4532 0151 1283 0366</w:t></w:r></w:p>" + string.Concat(Enumerable.Range(0, 400).Select(i => $"<w:p><w:r><w:t>Line {i}</w:t></w:r></w:p>")))));
        try
        {
            var read = await FileTools.ReadFileAsync(path, maxChars: 500);

            Assert.That(read.Ok, Is.True, read.Text);
            Assert.That(read.Text, Does.Contain("(document, cut off at 500 characters of ").And.Contain("Line 3").And.Not.Contain("0366"));
            Assert.That(read.Text, Does.EndWith("Line 399\n[That is its end. `read_file` with `query` finds the places about something in all of it.]"));

            var place = await FileTools.ReadFileAsync(path, maxChars: 500, about: "line 377");
            Assert.That(place.Text, Does.Contain("only the places about \"line 377\"").And.Contain("Line 375\nLine 376\nLine 377\nLine 378").And.Not.Contain("Line 12\n"));
            Assert.That((await FileTools.ReadFileAsync(path, maxChars: 500, about: "helicopter")).Text, Does.Contain("None of the words \"helicopter\" is in that file"));
        }
        finally { File.Delete(path); }
    }
}
