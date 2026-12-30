import ApplicationServices
import Foundation

/// A spreadsheet cell's place, from the address its app gives it as a name, such as "C7". The same as `SheetText.cs` on
/// Windows and Linux.
struct CellAddress: Hashable, Sendable, CustomStringConvertible {
    let row: Int, column: Int

    init(row: Int, column: Int) { (self.row, self.column) = (row, column) }

    init?(_ name: String?) {
        let text = (name ?? "").trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        let letters = text.unicodeScalars.prefix { ("A"..."Z").contains($0) }, digits = text.unicodeScalars.dropFirst(letters.count)
        guard (1...3).contains(letters.count), (1...7).contains(digits.count), digits.allSatisfy({ ("0"..."9").contains($0) }),
              let number = Int(String(String.UnicodeScalarView(digits))), number > 0 else { return nil }
        self.init(row: number - 1, column: letters.reduce(0) { $0 * 26 + Int($1.value) - 64 } - 1)
    }

    static func columnName(_ column: Int) -> String {
        var name = "", rest = column + 1
        while rest > 0 {
            name = String(UnicodeScalar(UInt8(65 + (rest - 1) % 26))) + name
            rest = (rest - 1) / 26
        }
        return name
    }

    /// One cell or several, as a sheet writes them: "B4", "B4:C9". nil when it is something else.
    static func chosen(_ says: String?) -> String? {
        let ends = (says ?? "").replacingOccurrences(of: "$", with: "").split(separator: ":", omittingEmptySubsequences: false).map { CellAddress(String($0)) }
        guard (1...2).contains(ends.count), !ends.contains(nil) else { return nil }
        return ends.compactMap { $0?.description }.joined(separator: ":")
    }

    var description: String { "\(Self.columnName(column))\(row + 1)" }
}

/// Several cells next to each other, written as sheets write it: "A1:C3", or whole rows "2:4" and columns "B:D".
struct CellRange: Equatable, Sendable, CustomStringConvertible {
    enum Lines: Sendable { case rows, columns }

    /// Marking goes cell by cell, so what is larger is left to the app's own commands.
    static let mostSteps = 400

    let first: CellAddress, last: CellAddress
    /// All of these rows or columns, and not only the cells between the two.
    var whole: Lines?

    var right: Int { last.column - first.column }
    var down: Int { last.row - first.row }

    init?(_ name: String?) {
        let ends = (name ?? "").split(separator: ":", omittingEmptySubsequences: false)
        guard ends.count == 2, let a = CellAddress(String(ends[0])), let b = CellAddress(String(ends[1])) else { return nil }
        first = CellAddress(row: min(a.row, b.row), column: min(a.column, b.column))
        last = CellAddress(row: max(a.row, b.row), column: max(a.column, b.column))
    }

    /// Whole rows or columns: "2", "2:4", "B", "B:D". Only to be asked where a sheet is open and nothing else has that name,
    /// because elsewhere "10:30" is a time and "2" a key.
    init?(lines name: String) {
        let ends = name.trimmingCharacters(in: .whitespacesAndNewlines).split(separator: ":", omittingEmptySubsequences: false)
        guard let from = ends.first, let to = ends.last, ends.count <= 2, ends.allSatisfy({ !$0.isEmpty }) else { return nil }
        let isRows = ends.allSatisfy { $0.allSatisfy { $0.isASCII && $0.isNumber } }, isColumns = ends.allSatisfy { $0.allSatisfy { $0.isASCII && $0.isLetter } }
        guard isRows || isColumns else { return nil }
        self.init(isRows ? "A\(from):A\(to)" : "\(from)1:\(to)1")
        whole = isRows ? .rows : .columns
    }

    /// Whether this is what a sheet says is chosen. For a whole row it names all its cells, as "A3:XFD3".
    func isSaid(by says: String?) -> Bool {
        guard let says = CellAddress.chosen(says), let there = CellRange(says.contains(":") ? says : "\(says):\(says)") else { return false }
        switch whole {
        case .rows: return there.first.row == first.row && there.last.row == last.row && there.right > 200
        case .columns: return there.first.column == first.column && there.last.column == last.column && there.down > 1_000
        case nil: return there.first == first && there.last == last
        }
    }

    var description: String {
        switch whole {
        case .rows: "\(first.row + 1):\(last.row + 1)"
        case .columns: "\(CellAddress.columnName(first.column)):\(CellAddress.columnName(last.column))"
        case nil: "\(first):\(last)"
        }
    }
}

/// The part of a spreadsheet that is on screen. Its cells are told as text and are in no list, which they would fill.
struct SheetGrid: Sendable {
    static let role = "Cell"
    private static let fewest = 12, maxLength = 6_000, columnsInARow = 16_384, firstID = 1_000_000

    let name: String
    let frame: CGRect
    let cells: [CellAddress: AXNodeSnapshot]
    /// What the sheet says is chosen: "B4" or "B4:C9".
    private(set) var chosen: String?

    /// A cell has the same number in every look, and none that a control in the list can have.
    static func id(of cell: CellAddress) -> Int { firstID + cell.row * columnsInARow + cell.column }
    static func isCell(_ id: Int) -> Bool { id >= firstID }

    /// nil when these are too few to be a sheet: a row can be called "A4" as well.
    init?(name: String, frame: CGRect, cells: [CellAddress: AXNodeSnapshot], chosen: String? = nil) {
        guard cells.count >= Self.fewest, Set(cells.keys.map(\.row)).count > 1, Set(cells.keys.map(\.column)).count > 1 else { return nil }
        (self.name, self.frame, self.cells) = (name, frame, cells)
        self.chosen = chosen ?? cells.first { $0.value.isFocused }?.key.description
    }

    /// The field over a sheet that holds the address of the chosen cells. The line in which a cell is changed stands to the
    /// right of it, and can read "B7" as well.
    func nameBox(in controls: [AXNodeSnapshot]) -> AXNodeSnapshot? {
        controls.filter {
            (TargetResolver.isTextField(role: $0.role) || TargetResolver.normalizedRole($0.role) == "combobox") && CellAddress.chosen($0.value) != nil && $0.frame.maxY <= frame.minY + 2
        }.min { ($0.x, $0.y) < ($1.x, $1.y) }
    }

    /// The cells themselves do not know when several are chosen.
    func chosen(by controls: [AXNodeSnapshot]) -> SheetGrid {
        var grid = self
        grid.chosen = CellAddress.chosen(nameBox(in: controls)?.value) ?? chosen
        return grid
    }

    /// The cell of that address, or where to begin with several. `lines`: whole rows and columns as well.
    func cell(_ name: String, lines: Bool = false) -> (node: AXNodeSnapshot, several: CellRange?)? {
        if let one = CellAddress(name) { return cells[one].map { ($0, nil) } }
        if let several = CellRange(name) { return cells[several.first].map { ($0, several) } }
        guard lines, let several = CellRange(lines: name) else { return nil }
        // Any cell of the first row or column will do that is on screen.
        let there = cells.keys.filter { several.whole == .rows ? $0.row == several.first.row : $0.column == several.first.column }
        return there.min { ($0.row, $0.column) < ($1.row, $1.column) }.flatMap { cells[$0] }.map { ($0, several) }
    }

    /// What the cells say, without the empty ones.
    var texts: [CellAddress: String] { cells.compactMapValues { $0.value?.isEmpty == false ? $0.value : nil } }

    func says(_ words: String) -> Bool { cells.values.contains { NameMatching.fit(words, $0.value) >= .inside } }

    /// The first and the last one on screen.
    private var corners: (first: CellAddress, last: CellAddress) {
        let rows = cells.keys.map(\.row), columns = cells.keys.map(\.column)
        return (CellAddress(row: rows.min() ?? 0, column: columns.min() ?? 0), CellAddress(row: rows.max() ?? 0, column: columns.max() ?? 0))
    }
    var shown: String { "\(corners.first):\(corners.last)" }

    func text(_ redact: (String) -> String = { $0 }) -> String {
        let (first, last) = corners
        let next = CellAddress(row: first.row + 1, column: first.column + 1), column = CellAddress.columnName(next.column)
        let filled = Dictionary(grouping: texts, by: \.key.row).sorted { $0.key < $1.key }
        var text = "\(name.isEmpty ? "Sheet" : redact(name)), cells \(first) to \(last) on screen"
        if let chosen { text += ", \(chosen) selected" }
        if filled.isEmpty { text += ", all empty" }
        // Else the model writes the address into some box of the app, and what comes after goes to the wrong place.
        text += ". `press`, `ax_set_value` or `draw` at a cell by its address (`target`: \"\(first)\"). `press` \"\(first):\(next)\" marks several, "
            + "\"\(next.row + 1):\(next.row + 1)\" a whole row, \"\(column):\(column)\" a whole column"
        for (row, cells) in filled {
            text += "\n\(row + 1): " + cells.sorted { $0.key.column < $1.key.column }.map { at, says in
                let line = redact(says.split(whereSeparator: \.isNewline).joined(separator: " "))
                return "\(CellAddress.columnName(at.column))=\(line.count > 60 ? line.prefix(60) + "..." : line)"
            }.joined(separator: " | ")
            if text.count > Self.maxLength { return text + "\n..." }
        }
        return text
    }

    static func notOnScreenDetail(_ address: String, box: AXNodeSnapshot?) -> String {
        "cell \(address) is not on screen, so \(PressTargetPolicy.refusedMark). Scroll there"
            + (box.map { ", or write the address into \(TargetResolver.describe(role: $0.role, title: $0.title)) with `ax_set_value`" } ?? "") + "."
    }
}

// MARK: - In the app

extension AccessibilityEngine {
    /// The cells of a sheet that are on screen, when that is what these children are: they are called by their addresses.
    func readSheet(_ children: [AXUIElement], name: String, frame: CGRect?, clip: CGRect) -> (grid: SheetGrid, elements: [Int: AXUIElement])? {
        guard children.count >= 12, let frame, CellAddress(stringAttr(children[0], kAXTitleAttribute)) != nil else { return nil }
        let wanted = [kAXTitleAttribute, kAXValueAttribute, kAXPositionAttribute, kAXSizeAttribute, kAXFocusedAttribute] as CFArray
        let until = CFAbsoluteTimeGetCurrent() + 0.4
        var cells: [CellAddress: AXNodeSnapshot] = [:], elements: [Int: AXUIElement] = [:]
        for child in children {
            if CFAbsoluteTimeGetCurrent() > until { break }
            let has = multiAttrs(child, wanted, count: 5)
            guard let at = CellAddress(has[0] as? String), let whole = Self.extractFrame(posRaw: has[2], sizeRaw: has[3]),
                  let part = PlacePolicy.visiblePart(of: whole, in: clip.intersection(frame)) else { continue }
            let id = SheetGrid.id(of: at), says = has[1] as? String ?? (has[1] as? NSNumber)?.stringValue
            cells[at] = AXNodeSnapshot(
                id: id, role: SheetGrid.role, title: at.description, value: says?.trimmingCharacters(in: .whitespacesAndNewlines),
                x: Int(part.minX), y: Int(part.minY), w: Int(part.width), h: Int(part.height), isFocused: Self.extractBool(has[4]) == true, isEnabled: true
            )
            elements[id] = child
        }
        return SheetGrid(name: name, frame: frame, cells: cells).map { ($0, elements) }
    }

    /// The cell of the sheet in front that has the keyboard.
    func cellWithKeyboard() -> AXNodeSnapshot? {
        guard let field = focused(), let at = CellAddress(stringAttr(field, kAXTitleAttribute)) else { return nil }
        let id = SheetGrid.id(of: at)
        guard let (known, node) = lock.withLock({ elementCache[id].flatMap { element in snapshotCache[id].map { (element, $0) } } }) else { return nil }
        var (app, itsApp): (pid_t, pid_t) = (0, 0)
        AXUIElementGetPid(field, &app)
        AXUIElementGetPid(known, &itsApp)
        return app == itsApp ? node : nil
    }

    /// A sheet says yes to a press on a cell and stays where it was. It goes there when the cell is given the keyboard.
    func goTo(cell: AXNodeSnapshot, _ element: AXUIElement) -> Bool {
        InputClock.noteInput()
        AXUIElementSetAttributeValue(element, kAXFocusedAttribute as CFString, kCFBooleanTrue)
        // The keyboard can go there and leave other cells marked.
        return waits(150) { self.cellWithKeyboard()?.id == cell.id && (self.sheetBoxElement == nil || self.chosenCells() == cell.title) }
    }

    private var sheetBoxElement: AXUIElement? { lock.withLock { sheetBox } }

    /// What the sheet says is chosen. nil when it has no field for that, or says something else for a moment while it marks.
    private func chosenCells() -> String? { sheetBoxElement.flatMap { CellAddress.chosen(stringAttr($0, kAXValueAttribute)) } }

    /// Writes an address into the field over the sheet that says which cell is chosen, the way a person goes to a cell that
    /// is not on screen. By keys: a sheet takes no notice of a value that is put there.
    func goByBox(_ address: String, privacyShieldEnabled: Bool, excludedAppNames: Set<String>) -> Bool {
        guard let box = sheetBoxElement, let place = frameAttr(box), !InputInjector.shared.isSecureInputActive(),
              blockedAppReason(for: box, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) == nil else { return false }
        func hasKeyboard() -> Bool { focusFrame()?.intersects(place) == true }
        InputClock.noteInput()
        AXUIElementSetAttributeValue(box, kAXFocusedAttribute as CFString, kCFBooleanTrue)
        if !waits(200, for: hasKeyboard) {
            var app: pid_t = 0
            AXUIElementGetPid(box, &app)
            let middle = CGPoint(x: place.midX, y: place.midY)
            guard refusal(toPressAt: middle, for: [app], bringForward: true) == nil else { return false }
            InputInjector.shared.click(at: middle)
            guard waits(200, for: hasKeyboard) else { return false }
        }
        InputInjector.shared.pressHotkey(["cmd", "a"])
        InputInjector.shared.typeText(address)
        InputInjector.shared.pressHotkey(["enter"])
        let wanted = CellRange(address) ?? CellRange(lines: address) ?? CellRange("\(address):\(address)")
        return waits(600) { !hasKeyboard() && wanted?.isSaid(by: self.chosenCells()) == true }
    }

    /// Where the cell of that address is, or several together, such as "A1:B4". nil for any other name, and while a list lies
    /// over the sheet: that can have an "A4" of its own.
    func cellFrame(_ address: String) -> CGRect? {
        guard let cells = CellRange(address) ?? CellRange("\(address):\(address)"), lock.withLock({ seenPopups.popups.isEmpty }),
              let first = cachedNode(id: SheetGrid.id(of: cells.first)), let last = cachedNode(id: SheetGrid.id(of: cells.last)) else { return nil }
        return first.frame.union(last.frame)
    }

    /// Marks from the cell that has the keyboard on, the way the keyboard does it, which every sheet knows. Whole rows and
    /// columns have other keys in every app, so they are written into the field over the sheet when there is one.
    func mark(_ cells: CellRange, privacyShieldEnabled: Bool, excludedAppNames: Set<String>) -> Bool {
        if cells.whole != nil, goByBox(cells.description, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) { return true }
        for _ in 0..<cells.right { if !Task.isCancelled { InputInjector.shared.pressHotkey(["shift", "right"]) } }
        for _ in 0..<cells.down { if !Task.isCancelled { InputInjector.shared.pressHotkey(["shift", "down"]) } }
        switch cells.whole {
        case .rows: InputInjector.shared.pressHotkey(["shift", "space"])
        case .columns: InputInjector.shared.pressHotkey(["ctrl", "space"])
        case nil: break
        }
        return sheetBoxElement == nil || waits(400) { cells.isSaid(by: self.chosenCells()) }
    }

    /// Each line goes into the next cell down and each tab one cell to the right, the way a person fills a sheet. Some apps
    /// ask how to divide what is pasted. Delete takes away what the app has added by itself: it knows "Tom" from another row,
    /// and "To" would become that.
    func typeIntoCells(_ text: String) {
        let lines = text.replacingOccurrences(of: "\r\n", with: "\n").split(separator: "\n", omittingEmptySubsequences: false)
        for (i, line) in lines.enumerated() {
            if i > 0 { InputInjector.shared.pressHotkey(["enter"]) }
            for (j, says) in line.split(separator: "\t", omittingEmptySubsequences: false).map(String.init).enumerated() {
                if Task.isCancelled { return }
                if j > 0 { InputInjector.shared.pressHotkey(["tab"]) }
                if says.isEmpty { continue }
                InputInjector.shared.typeText(says)
                // What was pasted is in the cell already, and Delete would empty it.
                if says.count <= InputInjector.inlineTypingMaxLength { InputInjector.shared.pressHotkey(["forwarddelete"]) }
            }
        }
    }

    /// Goes to the cell, writes and leaves it with Enter, the way a person does it.
    func write(_ text: String, intoCell id: Int, backgroundOnly: Bool, privacyShieldEnabled: Bool, excludedAppNames: Set<String>) -> (ok: Bool, point: CGPoint?, detail: String) {
        let went = press(id: id, backgroundOnly: backgroundOnly, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames)
        guard went.ok, let (element, cell) = lock.withLock({ elementCache[id].flatMap { element in snapshotCache[id].map { (element, $0) } } }) else { return (false, went.point, went.detail) }
        guard cellWithKeyboard()?.id == id else { return (false, went.point, "cell \(cell.title) did not get the keyboard, so nothing was typed.") }
        if InputInjector.shared.isSecureInputActive() { return (false, went.point, "Paused: macOS Secure Input active") }
        let was = stringAttr(element, kAXValueAttribute)
        if text.isEmpty { InputInjector.shared.pressHotkey(["forwarddelete"]) } else { typeIntoCells(text) }
        InputInjector.shared.pressHotkey(["enter"])
        let what = "cell \(cell.title)"
        if text.isEmpty { return (true, went.point, "emptied \(what)") }
        var reads: String?
        _ = waits(EnteredValue.waitMs) {
            reads = self.stringAttr(element, kAXValueAttribute)
            return reads != was
        }
        let first = text.split(whereSeparator: { $0.isNewline || $0 == "\t" }).first.map(String.init) ?? text
        let told = EnteredValue.told(what, was: was, written: first, reads: reads)
        return (told.ok, went.point, told.detail)
    }
}
