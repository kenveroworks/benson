import CoreGraphics
import Foundation

/// Finds the button that sends what stands in a text field. Return there does what that button does, whatever the site or
/// the app is called. Works on any tree of controls, so the rules can be tested without opening a window;
/// `AccessibilityEngine` gives it the live one.
struct SendButtonReader<Node> {
    struct Traits {
        var isButton = false
        var name = ""
        var frame: CGRect?
    }

    var traits: (Node) -> Traits
    var parent: (Node) -> Node?
    var children: (Node) -> [Node]
    var isSame: (Node, Node) -> Bool
    /// True once reading has taken long enough.
    var isOutOfTime: () -> Bool = { false }

    static var maxLevels: Int { 7 }
    static var maxDepth: Int { 5 }
    static var maxNodes: Int { 90 }
    /// How many boxes before and after the one with the field are looked into, on every level.
    static var maxNeighbours: Int { 8 }
    static var reach: CGSize { CGSize(width: 120, height: 90) }

    /// What the nearest button that `sends` is called. The boxes around the field are looked into from the inside out, and only
    /// what lies right beside the field counts: a page can have a Send button somewhere else.
    func name(beside field: Node, sends: (String) -> Bool) -> String? {
        guard let frame = traits(field).frame, !frame.isEmpty else { return nil }
        let near = frame.insetBy(dx: -Self.reach.width, dy: -Self.reach.height)
        var left = Self.maxNodes
        func look(into node: Node, depth: Int) -> String? {
            guard left > 0, !isOutOfTime() else { return nil }
            left -= 1
            let it = traits(node)
            if let at = it.frame, !at.isEmpty, !at.intersects(near) { return nil }
            if it.isButton { return it.frame?.isEmpty == false && sends(it.name) ? it.name : nil }
            guard depth < Self.maxDepth else { return nil }
            for child in children(node) { if let name = look(into: child, depth: depth + 1) { return name } }
            return nil
        }
        var box = field
        for _ in 0..<Self.maxLevels {
            guard left > 0, !isOutOfTime(), let around = parent(box) else { return nil }
            let all = children(around), inside = box
            // The nearest first: what sends usually comes right behind the field.
            let order: [Int]
            if let at = all.firstIndex(where: { isSame($0, inside) }) {
                order = (1...Self.maxNeighbours).flatMap { [at + $0, at - $0] }.filter(all.indices.contains)
            } else { order = all.indices.suffix(Self.maxNeighbours).reversed() }
            for i in order { if let name = look(into: all[i], depth: 1) { return name } }
            box = around
        }
        return nil
    }

    /// False for a field that is much higher than its text: Return only begins a new line in the box of a letter or a form,
    /// and the field of a chat grows with what is written in it.
    static func returnSends(in frame: CGRect, text: String) -> Bool {
        let perRow = max(8, frame.width / 9)
        let rows = text.split(separator: "\n", omittingEmptySubsequences: false).reduce(0) { $0 + max(1, (CGFloat($1.count) / perRow).rounded(.up)) }
        return frame.height <= max(120, rows * 28 + 60)
    }
}
