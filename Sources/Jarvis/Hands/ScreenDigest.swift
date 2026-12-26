import CoreGraphics
import Foundation

/// What a screen says, to tell whether two looks saw the same: controls with their values and places, the text, the
/// window and the focus. Pixels do not count.
public struct ScreenDigest: Sendable, Equatable {
    public struct Item: Sendable, Hashable {
        let role: String
        let title: String
        var value = ""
        var isFocused = false
        var isSelected = false
        var isEnabled = true
        /// nil when it is nothing that opens and closes.
        var isExpanded: Bool?
        var x = 0, y = 0, w = 0, h = 0
        let isControl: Bool
        /// Part of the web page and not of the browser around it.
        var inPage = false
        /// In a menu, sheet, dialog or popover, which goes away by itself when something in it is pressed.
        var inPopup = false

        /// What it is called, wherever it stands.
        var name: String { isControl ? "\(role)\u{1F}\(title)" : title }
        var frame: CGRect { CGRect(x: x, y: y, width: w, height: h) }
        var center: CGPoint { CGPoint(x: frame.midX, y: frame.midY) }
    }

    public let app: pid_t
    public let window: String
    public let items: Set<Item>
    /// A web page is in the window, whatever is on it.
    public let hasPage: Bool
    /// The menus, sheets, dialogs and popovers that are open.
    let popups: [OpenPopup]
    let isPartial: Bool
    /// Names that are there and not in `items`: past the limit, or further down.
    let otherNames: Set<String>
    /// What the cells of a sheet say, and which are chosen.
    let cells: [CellAddress: String]
    let chosenCells: String?
    /// Which of them are on screen, as "A1:P40".
    let shownCells: String?

    public init(_ snapshot: DesktopContextSnapshot) {
        app = snapshot.pid
        window = snapshot.windowTitle
        hasPage = snapshot.hasPage
        popups = snapshot.popups
        isPartial = snapshot.isPartial
        func item(_ node: AXNodeSnapshot, isControl: Bool) -> Item {
            Item(
                role: node.role, title: node.title, value: node.value ?? "",
                isFocused: node.isFocused, isSelected: node.isSelected == true, isEnabled: node.isEnabled != false, isExpanded: node.isExpanded,
                x: node.x, y: node.y, w: node.w, h: node.h,
                isControl: isControl, inPage: snapshot.pageIDs.contains(node.id), inPopup: snapshot.popupIDs.contains(node.id)
            )
        }
        items = Set(snapshot.elements.map { item($0, isControl: true) } + snapshot.staticAnchors.map { item($0, isControl: false) })
        (cells, chosenCells) = (snapshot.grid?.texts ?? [:], snapshot.grid?.chosen)
        shownCells = snapshot.grid?.shown
        otherNames = Set((snapshot.alsoVisible + snapshot.further).map { item($0, isControl: true).name })
    }

    private init(_ other: ScreenDigest, items: Set<Item>) {
        (app, window, hasPage, popups, isPartial, otherNames) = (other.app, other.window, other.hasPage, other.popups, other.isPartial, other.otherNames)
        (cells, chosenCells, shownCells) = (other.cells, other.chosenCells, other.shownCells)
        self.items = items
    }

    /// The same screen with another value in one control.
    func replacing(_ item: Item, value: String) -> ScreenDigest {
        var items = items, new = item
        new.value = value
        items.remove(item)
        items.insert(new)
        return ScreenDigest(self, items: items)
    }

    public static func == (a: Self, b: Self) -> Bool { a.app == b.app && a.window == b.window && a.popups.count == b.popups.count && a.items == b.items && a.hasSameCells(as: b) }

    func hasSameCells(as other: ScreenDigest) -> Bool { chosenCells == other.chosenCells && cells == other.cells }

    public var isEmpty: Bool { items.isEmpty }
}

/// One look, with when it was taken. Two looks only compare when both were taken with the same limit.
public struct ScreenReading: Sendable, Equatable {
    public let digest: ScreenDigest
    /// System uptime.
    public let startedAt: Double
    public let finishedAt: Double
    public let maxElements: Int

    public init(digest: ScreenDigest, startedAt: Double, finishedAt: Double, maxElements: Int) {
        self.digest = digest
        self.startedAt = startedAt
        self.finishedAt = finishedAt
        self.maxElements = maxElements
    }

    /// Whether this look shows the screen as it was right before a step: nothing was pressed or typed since it began,
    /// and it was done before the step acted.
    public func isBefore(stepActedAt acted: Double, lastInputBeforeStep: Double) -> Bool {
        lastInputBeforeStep < startedAt && finishedAt <= acted
    }

    /// Recent enough to go to the model as it is.
    func isFresh(at now: Double, lastInput: Double) -> Bool { now - finishedAt <= 0.15 && lastInput < startedAt }

    /// Whether a step left everything as it was. Without a sure look from before the step, that cannot be said.
    public static func nothingChanged(before: ScreenReading?, after: ScreenReading, stepActedAt acted: Double, lastInputBeforeStep: Double) -> Bool {
        guard let before, before.maxElements == after.maxElements, !before.digest.isEmpty,
              before.isBefore(stepActedAt: acted, lastInputBeforeStep: lastInputBeforeStep) else { return false }
        return before.digest == after.digest
    }
}
