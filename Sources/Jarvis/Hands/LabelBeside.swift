import CoreGraphics
import Foundation

/// Names a field that its app gives no name, the way a person does: by the words next to it. The same as `LabelBeside.cs` on
/// Windows and Linux.
enum LabelBeside {
    /// Words above a field stand this close to it.
    private static let mostAbove = 14
    private static let sameEdge = 12
    /// Forms put the names in one column and the fields in another, with room between them.
    private static let mostLeft = 220
    /// What is higher is a page to write on.
    private static let mostHeight = 60
    /// Room for a line or two of hint between a field and the words above it.
    private static let mostHint = 60

    /// Whether a control is one to name: it holds something, and its app says nothing about it.
    static func isNameless(_ node: AXNodeSnapshot) -> Bool {
        (node.title.isEmpty || node.title == "(unlabeled)") && TargetResolver.holdsAChoice(role: node.role, value: nil) && !TargetResolver.isSwitch(node)
            && TargetResolver.normalizedRole(node.role) != "radiobutton"
    }

    /// The words left of it in the same row with no other control in between, else those right above it. nil when there are
    /// none.
    static func name(of field: AXNodeSnapshot, controls: [AXNodeSnapshot], texts: [AXNodeSnapshot]) -> String? {
        guard field.h <= mostHeight else { return nil }
        let others = controls.filter { $0.id != field.id }.map { (node: $0, isText: false) } + texts.map { (node: $0, isText: true) }
        func nearest(_ gap: (AXNodeSnapshot) -> Int, within most: Int, where fits: (AXNodeSnapshot) -> Bool) -> (node: AXNodeSnapshot, isText: Bool)? {
            others.filter { fits($0.node) && (-4...most).contains(gap($0.node)) }.min { gap($0.node) < gap($1.node) }
        }
        let left = nearest({ field.x - ($0.x + $0.w) }, within: mostLeft) { abs($0.center.y - field.center.y) <= max(6, CGFloat(min($0.h, field.h)) / 2) }
        if let left { return left.isText ? left.node.title : nil }
        let above = nearest({ field.y - ($0.y + $0.h) }, within: mostAbove) { abs($0.x - field.x) <= sameEdge }
        return above.flatMap { $0.isText ? $0.node.title : nil }
    }

    /// Whether these words can belong to that field: they stand around it, in front of it in its row, or above it. What is
    /// switched on or chosen can have them behind it.
    static func belong(_ words: AXNodeSnapshot, to field: AXNodeSnapshot) -> Bool {
        if words.frame.contains(field.center) { return true }
        if words.center.y >= CGFloat(field.y - 4), words.center.y <= CGFloat(field.y + field.h + 4) {
            return words.x < field.x || TargetResolver.isSwitch(field) || TargetResolver.normalizedRole(field.role) == "radiobutton"
        }
        return (-4...mostHint).contains(field.y - (words.y + words.h)) && words.x < field.x + field.w && words.x + words.w > field.x - sameEdge
    }
}
