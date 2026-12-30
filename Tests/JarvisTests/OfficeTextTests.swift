import XCTest
@testable import JarvisCore

/// The same examples as in `OfficeTextTests.cs`.
final class OfficeTextTests: XCTestCase {
    /// A zip whose parts are not packed. What is packed is tried with a file that macOS itself has zipped.
    private func zip(_ parts: [(String, String)]) -> Data {
        /// Numbers with the lowest byte first, each with its length.
        func numbers(_ all: (Int, Int)...) -> Data { Data(all.flatMap { n, length in (0..<length).map { UInt8((n >> (8 * $0)) & 255) } }) }
        var file = Data(), list = Data()
        for (name, text) in parts {
            let start = file.count, body = Data(text.utf8), title = Data(name.utf8)
            let sizes = numbers((0, 4), (body.count, 4), (body.count, 4), (title.count, 2), (0, 2))
            for piece in [numbers((0x0403_4B50, 4), (20, 2), (0, 8)), sizes, title, body] { file.append(piece) }
            for piece in [numbers((0x0201_4B50, 4), (20, 2), (20, 2), (0, 8)), sizes, numbers((0, 2), (0, 2), (0, 2), (0, 4), (start, 4)), title] { list.append(piece) }
        }
        let end = numbers((0x0605_4B50, 4), (0, 4), (parts.count, 2), (parts.count, 2), (list.count, 4), (file.count, 4), (0, 2))
        return file + list + end
    }

    private func read(_ parts: (String, String)...) -> String { OfficeText.read(zip(parts), most: 100_000) ?? "(cannot be read)" }
    private func lines(_ all: String...) -> String { all.joined(separator: "\n") }
    private func relations(_ all: (String, String)...) -> String {
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\(all.map { "<Relationship Id=\"\($0.0)\" Type=\"x\" Target=\"\($0.1)\"/>" }.joined())</Relationships>"
    }
    private func document(_ body: String) -> (String, String) {
        ("word/document.xml", "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"><w:body>\(body)</w:body></w:document>")
    }

    func testAWordFileIsReadParagraphByParagraphAndATableRowByRow() {
        let text = read(document("""
            <w:p><w:pPr><w:tabs><w:tab w:val="left" w:pos="720"/></w:tabs></w:pPr><w:r><w:t>Dear </w:t></w:r><w:r><w:t>Ana,</w:t></w:r></w:p>
            <w:p><w:r><w:t>the total is</w:t><w:tab/><w:t>12 &amp; more</w:t><w:br/><w:t>as agreed</w:t></w:r></w:p>
            <w:tbl><w:tr><w:tc><w:p><w:r><w:t>Item</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Price</w:t></w:r></w:p></w:tc></w:tr>
            <w:tr><w:tc><w:p><w:r><w:t>Pens</w:t></w:r></w:p><w:p><w:r><w:t>(blue)</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>3</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
            <w:p><mc:AlternateContent><mc:Choice><w:r><w:t>Once</w:t></w:r></mc:Choice><mc:Fallback><w:r><w:t>Once</w:t></w:r></mc:Fallback></mc:AlternateContent></w:p>
            """))
        XCTAssertEqual(text, lines("Dear Ana,", "the total is\t12 & more", "as agreed", "Item\tPrice", "Pens (blue)\t3", "Once"))
    }

    func testSlidesAreReadInTheOrderTheyAreShown() {
        let names = "xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\""
        func slide(_ text: String) -> String { "<p:sld \(names)><p:txBody><a:p><a:r><a:t>\(text)</a:t></a:r></a:p></p:txBody></p:sld>" }
        let text = read(
            ("ppt/presentation.xml", "<p:presentation \(names)><p:sldIdLst><p:sldId id=\"256\" r:id=\"rId7\"/><p:sldId id=\"257\" r:id=\"rId3\"/></p:sldIdLst></p:presentation>"),
            ("ppt/_rels/presentation.xml.rels", relations(("rId3", "slides/slide1.xml"), ("rId7", "/ppt/slides/slide2.xml"))),
            ("ppt/slides/slide1.xml", slide("Thank you")), ("ppt/slides/slide2.xml", slide("Welcome"))
        )
        XCTAssertEqual(text, lines("[Slide 1]", "Welcome", "", "[Slide 2]", "Thank you"))
    }

    func testAWorkbookSaysWhatTheUserSeesAndWhere() {
        let main = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\""
        let text = read(
            ("xl/workbook.xml", "<workbook \(main)><sheets><sheet name=\"Trips\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"Empty\" sheetId=\"2\" r:id=\"rId2\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", relations(("rId1", "worksheets/sheet1.xml"), ("rId2", "worksheets/sheet2.xml"))),
            ("xl/sharedStrings.xml", "<sst \(main)><si><t>City</t></si><si><r><t>New </t></r><r><t>York</t></r><rPh><t>no</t></rPh></si><si/></sst>"),
            ("xl/styles.xml", """
                <styleSheet \(main)><numFmts><numFmt numFmtId="164" formatCode="dd\\.mm\\.yyyy"/><numFmt numFmtId="165" formatCode="0.00 &quot;days&quot;"/></numFmts><cellStyleXfs><xf numFmtId="14"/></cellStyleXfs>\
                <cellXfs><xf numFmtId="0"/><xf numFmtId="14"/><xf numFmtId="164"/><xf numFmtId="165"/><xf numFmtId="22"/></cellXfs></styleSheet>
                """),
            ("xl/worksheets/sheet1.xml", """
                <worksheet \(main)><sheetData>
                <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="inlineStr"><is><t>Day</t></is></c><c r="D1" t="str"><f>A1</f><v>Long</v></c></row>
                <row r="2"/>
                <row r="4"><c r="A4" t="s"><v>1</v></c><c r="B4" s="1"><v>46380</v></c><c r="C4" s="2"><v>46381</v></c><c r="D4" s="3"><v>12.5</v></c><c r="E4" t="b"><v>1</v></c><c r="F4" s="4"><v>46380.5</v></c><c r="G4" s="1"/></row>
                </sheetData></worksheet>
                """),
            ("xl/worksheets/sheet2.xml", "<worksheet \(main)><sheetData/></worksheet>")
        )
        XCTAssertEqual(text, lines("[Trips]", "1\tCity\tDay\t\tLong", "4\tNew York\t2026-12-24\t2026-12-25\t12.50 days\tTRUE\t2026-12-24 12:00:00", "", "[Empty]"))
    }

    func testANumberReadsTheWayTheSheetShowsIt() {
        let accounting = "_(* #,##0_);_(* \\(#,##0\\);_(* \"-\"??_);_(@_)", euro = "[$€-407]\\ #,##0.00;[Red]-[$€-407]\\ #,##0.00"
        for (kept, format, shown) in [
            ("0.0910384615384615", "0.00%", "9.10%"), ("1234.5", "#,##0.00", "1,234.50"), ("1234.5", euro, "€ 1,234.50"), ("-1234.5", euro, "-€ 1,234.50"),
            ("-7", accounting, "(7)"), ("0", accounting, "-"), ("1234567", accounting, "1,234,567"), ("-7", "#,##0_);\\(#,##0\\)", "(7)"),
            ("7", "000", "007"), ("0.5", "# ?/?", "0.5"), ("0.30000000000000004", "General", "0.3"), ("0.0000123", "General", "1.23E-05"),
            ("4532015112830366", "General", "4532015112830366"), ("12", "0\" o'clock\"", "12 o'clock"), ("n/a", "0.00", "n/a"),
            ("2.675", "0.00", "2.68"), ("-0.001", "0.00", "0.00"), ("0.25", "#.##", ".25"), ("1234567", "#,##0,", "1,235"), ("1234567", "0.0,,\"M\"", "1.2M"), ("1234567", "#,##0,.0", "1,234.6"),
            ("123456789", "000-00-0000", "123-45-6789"), ("12345678", "000-00-0000", "012-34-5678"), ("5551234567", "(000) 000-0000", "(555) 123-4567"),
            ("12345", "0.00E+00", "1.23E+04"), ("0.5", "[<1]0%;0", "0.5"), ("-2.5", "General", "-2.5"), ("0", "General", "0")
        ] { XCTAssertEqual(CellNumber.shown(kept, format: format), shown, "\(kept) as \(format)") }
        for (format, kept, shown) in [(9, "0.25", "25%"), (10, "0.25", "25.00%"), (4, "1234", "1,234.00"), (44, "1234", "1,234.00"), (0, "2.5", "2.5")] {
            XCTAssertEqual(CellNumber.shown(kept, format: CellNumber.builtIn(format)), shown, "\(format)")
        }
    }

    private let lease = (1...60).map { line in
        switch line {
        case 1: "[Page 1]"
        case 30: "[Page 2]"
        case 12: "The rent is due on the first of the month."
        case 44: "The tenant may keep a dog"
        case 45: "or other small pets in the flat."
        default: "This is the rule with the number \(line) for the tenant."
        }
    }.joined(separator: "\n")

    func testOnlyThePlacesThatAQuestionIsAboutAreToldWithThePageTheyAreOn() throws {
        let pets = try XCTUnwrap(TextSearch.around(lease, about: "is the tenant allowed pets", most: 400))
        XCTAssertTrue(pets.hasPrefix("…\n[Page 2]\n…\n") && pets.hasSuffix("…"), pets)
        XCTAssertTrue(pets.contains("The tenant may keep a dog\nor other small pets in the flat.\n"), pets)
        XCTAssertTrue(pets.count <= 400 && !pets.contains("rent is due"), pets)
        let rent = try XCTUnwrap(TextSearch.around(lease, about: "when is the rent due", most: 300))
        XCTAssertTrue(rent.contains("[Page 1]") && rent.contains("first of the month") && !rent.contains("dog"), rent)
        XCTAssertNil(TextSearch.around(lease, about: "swimming pool", most: 300))
    }

    func testAParagraphInOneLongLineIsNotToldWhole() throws {
        let text = (1...900).map { $0 == 700 ? "helicopter" : "word\($0)" }.joined(separator: " ")
        let found = try XCTUnwrap(TextSearch.around(text, about: "helicopter", most: 1_500))
        XCTAssertTrue(found.contains("helicopter") && !found.contains("word12 ") && found.count < 2_500, found)
    }

    private func content(_ body: String) -> (String, String) {
        ("content.xml", """
            <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" \
            xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0"><office:body>\(body)</office:body></office:document-content>
            """)
    }

    func testAnOpenDocumentTextIsReadWithoutItsNotesToTheSide() {
        let text = read(content("""
            <office:text>
            <text:h>Report</text:h>
            <text:p>Sales<text:s text:c="2"/>rose <text:span>by <text:span>4%</text:span></text:span><office:annotation><text:p>Is that so?</text:p></office:annotation><text:tab/>again<text:line-break/>and again</text:p>
            <text:p/>
            <table:table table:name="Table1"><table:table-row><table:table-cell><text:p>North</text:p></table:table-cell><table:table-cell><text:p>7</text:p></table:table-cell></table:table-row></table:table>
            </office:text>
            """))
        XCTAssertEqual(text.replacingOccurrences(of: "\n\n", with: "\n"), lines("Report", "Sales  rose by 4%\tagain", "and again", "North\t7"))
    }

    func testAnOpenDocumentSheetDoesNotWriteItsEmptyRowsAndCellsOut() {
        let text = read(content("""
            <office:spreadsheet><table:table table:name="Sheet1">
            <table:table-row><table:table-cell><text:p>Name</text:p></table:table-cell><table:table-cell table:number-columns-repeated="2"><text:p>x</text:p></table:table-cell><table:table-cell table:number-columns-repeated="16000"/></table:table-row>
            <table:table-row table:number-rows-repeated="3"><table:table-cell table:number-columns-repeated="16384"/></table:table-row>
            <table:table-row><table:table-cell/><table:table-cell><text:p>7</text:p></table:table-cell></table:table-row>
            <table:table-row table:number-rows-repeated="1048570"><table:table-cell table:number-columns-repeated="16384"/></table:table-row>
            </table:table></office:spreadsheet>
            """))
        XCTAssertEqual(text, lines("[Sheet1]", "1\tName\tx\tx", "5\t\t7"))
    }

    func testAnOpenDocumentPresentationIsReadSlideBySlide() {
        let pages = "<office:presentation><draw:page draw:name=\"page1\"><text:p>Hello</text:p></draw:page><draw:page draw:name=\"page2\"><text:p>Bye</text:p></draw:page></office:presentation>"
        XCTAssertEqual(read(content(pages)), lines("[Slide 1]", "Hello", "", "[Slide 2]", "Bye"))
    }

    func testWhatCannotBeReadIsNoReasonToFail() {
        XCTAssertNil(OfficeText.read(Data("no zip at all".utf8), most: 1_000))
        XCTAssertNil(OfficeText.read(zip([("readme.txt", "hello")]), most: 1_000))
        XCTAssertNil(OfficeText.read(zip([("word/document.xml", "<w:document")]), most: 1_000))
        XCTAssertNil(OfficeText.read(zip([("word/document.xml", "<!DOCTYPE d [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><d>&x;</d>")]), most: 1_000), "nothing outside the file is read")
        XCTAssertNil(OfficeText.read(zip([("word/document.xml", "<d><t>\(String(repeating: "a", count: 60_000_000))</t></d>")]), most: 1_000), "a small file that unpacks to a huge one")
    }

    /// Packed by macOS, as real files are, and with a secret in it.
    func testReadingADocumentHidesSecretsAndSaysWhenItWasCut() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("office-\(UUID().uuidString)"), path = folder.appendingPathComponent("order.docx").path
        try FileManager.default.createDirectory(at: folder.appendingPathComponent("word"), withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let paragraphs = (["Pay with 4532 0151 1283 0366"] + (0..<400).map { "Line \($0)" }).map { "<w:p><w:r><w:t>\($0)</w:t></w:r></w:p>" }.joined()
        try document(paragraphs).1.write(to: folder.appendingPathComponent("word/document.xml"), atomically: true, encoding: .utf8)
        let zip = Process()
        zip.executableURL = URL(fileURLWithPath: "/usr/bin/zip")
        (zip.arguments, zip.currentDirectoryURL) = (["-q", "-r", path, "word"], folder)
        try zip.run()
        zip.waitUntilExit()
        XCTAssertLessThan(try Data(contentsOf: URL(fileURLWithPath: path)).count, 8_000, "it is packed")
        let read = FileTools.readFile(atPath: path, maxChars: 500)
        XCTAssertTrue(read.ok && read.text.contains("cut off at 500 characters") && read.text.contains("Line 3"), read.text)
        XCTAssertFalse(PrivacyRedactor.redactText(read.text).contains("0366"))
        XCTAssertTrue(read.text.contains("Line 399\n[That is its end. `read_file` with `query` finds the places about something in all of it.]"), read.text)
        let place = FileTools.readFile(atPath: path, maxChars: 500, about: "line 377").text
        XCTAssertTrue(place.contains("only the places about \"line 377\"") && place.contains("Line 375\nLine 376\nLine 377\nLine 378") && !place.contains("Line 12\n"), place)
        XCTAssertTrue(FileTools.readFile(atPath: path, maxChars: 500, about: "helicopter").text.contains("None of the words \"helicopter\" is in that file"))
    }
}
