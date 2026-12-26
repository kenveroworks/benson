import CoreGraphics
import Foundation
import XCTest
@testable import JarvisCore

/// The cells of a spreadsheet: read as text, pressed by their address, and in no list.
@MainActor
final class SheetTests: XCTestCase {
    /// Columns A to D, rows `rows`, the name box "A2" over them.
    private func sheet(_ says: [String: String] = [:], chosen: String? = "A2", rows: ClosedRange<Int> = 1...6) -> SheetGrid {
        var cells: [CellAddress: AXNodeSnapshot] = [:]
        for row in rows {
            for column in 0..<4 {
                let at = CellAddress(row: row - 1, column: column)
                cells[at] = AXNodeSnapshot(
                    id: SheetGrid.id(of: at), role: SheetGrid.role, title: at.description, value: says[at.description] ?? "", x: 100 + column * 80, y: 200 + (row - rows.lowerBound) * 20, w: 80, h: 20
                )
            }
        }
        return SheetGrid(name: "Sheet list", frame: CGRect(x: 100, y: 200, width: 320, height: rows.count * 20), cells: cells, chosen: chosen)!
    }

    private func box(_ says: String) -> ScriptedApp.Node { ScriptedApp.button(says, 100, 150, role: "ComboBox", value: says) }

    private func show(_ app: ScriptedApp) -> ScreenWatch {
        let watch = ScreenWatch(source: app, interrupted: { false })
        watch.show(app.snapshot(), limit: 120)
        return watch
    }

    func testAddressesAreReadTheWaySheetsWriteThem() {
        XCTAssertEqual(CellAddress("C7"), CellAddress(row: 6, column: 2))
        XCTAssertEqual(CellAddress(" xfd12 ")?.description, "XFD12")
        XCTAssertEqual(CellAddress("AA10"), CellAddress(row: 9, column: 26))
        for name in ["", "C", "7", "C0", "ABCD1", "Q3 sales", "A1B", "\u{C4}1"] { XCTAssertNil(CellAddress(name), name) }
        XCTAssertEqual([0, 25, 26, 701, 702].map(CellAddress.columnName), ["A", "Z", "AA", "ZZ", "AAA"])
        XCTAssertEqual(CellAddress.chosen("$B$4"), "B4")
        XCTAssertEqual(CellAddress.chosen("b4:C9"), "B4:C9")
        for name in ["Total", "B4:", "B4:C9:D1", "10:30"] { XCTAssertNil(CellAddress.chosen(name), name) }
    }

    func testRangesAndWholeLines() {
        let range = CellRange("C5:A2")
        XCTAssertEqual(range?.description, "A2:C5")
        XCTAssertEqual(range?.right, 2)
        XCTAssertEqual(range?.down, 3)
        XCTAssertNil(CellRange("2:4"))
        XCTAssertEqual(CellRange(lines: "2:4")?.description, "2:4")
        XCTAssertEqual(CellRange(lines: "2")?.whole, .rows)
        XCTAssertEqual(CellRange(lines: "D:B")?.description, "B:D")
        XCTAssertEqual(CellRange("B2:C4")?.isSaid(by: "$B$2:$C$4"), true)
        XCTAssertEqual(CellRange("B2:B2")?.isSaid(by: "B2"), true)
        XCTAssertEqual(CellRange(lines: "3:4")?.isSaid(by: "A3:XFD4"), true)
        XCTAssertEqual(CellRange(lines: "3:4")?.isSaid(by: "A2:XFD5"), false)
        XCTAssertEqual(CellRange(lines: "B")?.isSaid(by: "B1"), false)
        XCTAssertEqual(CellRange(lines: "B")?.isSaid(by: "B1:B1048576"), true)
        for name in ["B:2", ":", "2:3:4", "Save as", ""] { XCTAssertNil(CellRange(lines: name), name) }
    }

    func testTheModelReadsWhatTheCellsSay() {
        let text = sheet(["A1": "Name", "B1": "Amount", "A2": "Tom", "B2": "12", "D4": String(repeating: "x", count: 80)]).text()
        XCTAssertTrue(text.hasPrefix("Sheet list, cells A1 to D6 on screen, A2 selected."), text)
        XCTAssertTrue(text.contains("\n1: A=Name | B=Amount\n2: A=Tom | B=12\n4: D=\(String(repeating: "x", count: 60))..."), text)
        XCTAssertTrue(text.contains("`press` \"A1:B2\" marks several, \"2:2\" a whole row, \"B:B\" a whole column"), text)
        XCTAssertTrue(sheet().text().contains(", all empty."))
        XCTAssertTrue(sheet(["A1": "4111"]).text { $0.replacingOccurrences(of: "4111", with: "[hidden]") }.contains("A=[hidden]"))
    }

    func testAFewThingsWithSuchNamesAreNoSheet() {
        let cells = sheet().cells
        XCTAssertNil(SheetGrid(name: "", frame: .zero, cells: cells.filter { $0.key.row < 2 }))
        XCTAssertNil(SheetGrid(name: "", frame: .zero, cells: sheet(rows: 1...20).cells.filter { $0.key.column == 0 }))
    }

    func testTheBoxOverTheSheetSaysWhatIsChosen() {
        let line = ScriptedApp.button("B7", 300, 150, role: "TextArea", value: "B7").node, below = ScriptedApp.button("C3", 0, 700, role: "TextField", value: "C3").node
        let grid = sheet().chosen(by: [line, below, box("B2:C4").node])
        XCTAssertEqual(grid.chosen, "B2:C4")
        XCTAssertEqual(sheet().chosen(by: [below]).chosen, "A2")
    }

    func testTheListTellsTheSheetAndHasNoCells() {
        let app = ScriptedApp()
        app.set(box("A2"))
        app.grid = sheet(["A1": "Name"])
        let told = app.snapshot().compactPromptSummary()
        XCTAssertTrue(told.contains("Sheet list, cells A1 to D6 on screen"), told)
        XCTAssertTrue(told.contains("AX Elements (1,"), told)
    }

    func testAnAddressMeansTheCellAndNotTheBoxThatSaysIt() async {
        let app = ScriptedApp()
        app.set(box("A2"), ScriptedApp.button("Save", 10, 10))
        app.grid = sheet()
        let watch = show(app)
        for (name, first, cells) in [("A2", "A2", nil), ("c3", "C3", nil), ("B2:C4", "B2", "B2:C4"), ("3:4", "A3", "3:4"), ("B", "B1", "B:B")] as [(String, String, String?)] {
            let found = await watch.find(name, orLonger: false)
            guard case .one(let match, false) = found.pick else { return XCTFail(name) }
            XCTAssertEqual(match.node.title, first)
            XCTAssertTrue(SheetGrid.isCell(match.node.id))
            XCTAssertEqual(found.cells?.description, cells)
        }
        // A button of that name comes first where the name is no address.
        app.add(ScriptedApp.button("B", 400, 10))
        guard case .one(let match, _) = await watch.find("B", orLonger: false).pick else { return XCTFail() }
        XCTAssertEqual(match.node.role, "Button")
    }

    func testASizeOfPaperInAListOverTheSheetIsNoCell() async {
        let app = ScriptedApp()
        app.set(ScriptedApp.button("A4", 120, 220, role: "MenuItem", popup: true))
        app.grid = sheet()
        app.popups = [OpenPopup(name: "Paper", frame: CGRect(x: 100, y: 200, width: 200, height: 200))]
        guard case .one(let match, _) = await show(app).find("A4", orLonger: false).pick else { return XCTFail() }
        XCTAssertEqual(match.node.role, "MenuItem")
    }

    func testACellThatIsNotOnScreenIsNotGuessed() async {
        let app = ScriptedApp()
        app.set(box("A2"))
        app.grid = sheet()
        let watch = show(app)
        guard case .refused(let why)? = await watch.cellInSheet("B200") else { return XCTFail() }
        XCTAssertTrue(why.contains("cell B200 is not on screen") && why.contains("ComboBox \"A2\""), why)
        XCTAssertTrue(PressTargetPolicy.isRefusal(why))
        let isNone = await watch.cellInSheet("Total") == nil
        XCTAssertTrue(isNone)
        // It has been scrolled to.
        app.grid = sheet(rows: 198...203)
        guard case .ready(let cell)? = await watch.cellInSheet("B200") else { return XCTFail() }
        XCTAssertEqual(cell.title, "B200")
    }

    func testAnAddressWrittenIntoTheBoxGoesToTheCell() {
        let app = ScriptedApp()
        app.set(box("A2"), ScriptedApp.field("Find", 400, 150))
        app.grid = sheet()
        let watch = show(app), list = app.snapshot().elements
        XCTAssertEqual(watch.addressWritten(into: list[0], "$C$3"), "C3")
        XCTAssertNil(watch.addressWritten(into: list[0], "Total"))
        XCTAssertEqual(watch.addressWritten(into: list[0], "B200"), "B200")
        XCTAssertNil(watch.addressWritten(into: list[1], "C3"))
        // The model's own Enter after it would go one cell further.
        let went = StepOutcome(step: ActionStep(op: "ax_set_value", text: "C3", target: "A2"), ok: true, detail: EnteredValue.wentDetail("C3"))
        XCTAssertTrue(EnteredValue.isDone(ActionStep(op: "key", key: "enter"), after: went))
    }

    func testWhatChangedInTheCellsIsTold() {
        let app = ScriptedApp()
        app.set(box("A2"))
        app.grid = sheet(["A1": "Name", "B1": "Amount"])
        let watch = show(app)
        app.grid = sheet(["A1": "Name", "C2": "Friday"], chosen: "C3")
        XCTAssertTrue(watch.receipt(app.snapshot()).contains("cells: B1 is now empty, C2 is now \"Friday\""), watch.receipt(app.snapshot()))
        // Another part of the sheet is no news about its cells.
        app.grid = sheet(["A9": "Zoe"], rows: 5...10)
        XCTAssertFalse(watch.receipt(app.snapshot()).contains("cells:"))
    }

    func testGoingToACellIsAnAnswer() {
        let app = ScriptedApp()
        app.set(box("A2"))
        app.grid = sheet()
        let before = ScreenDigest(app.snapshot())
        app.grid = sheet(chosen: "B3")
        XCTAssertTrue(ScreenChange.answered(before: before, now: ScreenDigest(app.snapshot()), byPress: true))
        XCTAssertNotEqual(before, ScreenDigest(app.snapshot()))
        app.grid = sheet(["B3": "7"], chosen: "A2")
        XCTAssertFalse(ScreenChange.onlyClosed(before: before, now: ScreenDigest(app.snapshot())))
    }

    func testTheKeyboardStaysInTheCells() {
        let app = ScriptedApp()
        app.grid = sheet()
        let run = StepRun(watch: show(app)), cell = sheet().cell("B2")?.node
        run.took(ActionStep(op: "press", target: "B2"), StepResult(ok: true, detail: "", control: cell))
        XCTAssertTrue(run.isInCells)
        XCTAssertFalse(run.isInField)
        run.took(ActionStep(op: "hotkey", keys: ["shift", "tab"]), StepResult(ok: true, detail: ""))
        XCTAssertTrue(run.isInCells)
        run.took(ActionStep(op: "hotkey", keys: ["cmd", "f"]), StepResult(ok: true, detail: ""))
        XCTAssertFalse(run.isInCells)
    }
}
