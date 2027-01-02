import CoreGraphics
import Foundation

/// Something a person did with the mouse or the keyboard while they show Benson a task. Which letter was typed is never in it:
/// a key that writes something only comes as `.typed`.
struct HandMove: Equatable, Sendable {
    enum Kind: Sendable { case press, rightPress, drag, typed, keys, scroll }

    var kind: Kind
    /// Milliseconds since the Mac started.
    var time: Int
    /// Where the mouse was, or where it began to drag.
    var at = CGPoint.zero
    /// Where it let go.
    var to = CGPoint.zero
    /// A key or a shortcut that writes nothing: "enter", or "cmd" and "t". Named as `InputInjector` presses them.
    var keys: [String] = []
    /// How far the wheel was turned, up is positive.
    var turns = 0

    /// A mouse button that was let go this far away has dragged something.
    static let dragPoints: CGFloat = 12

    private static let named: Set<String> = [
        "enter", "tab", "escape", "up", "down", "left", "right", "home", "end", "pageup", "pagedown", "forwarddelete"
    ]

    /// What a key that went down stands for. Nil for one that says nothing by itself.
    /// - `name`: its name, or for a key that writes something what is on it, in small letters.
    /// - `writes`: it writes something, or takes away what was written.
    /// - `command`: the keys held with it that make it a shortcut ("cmd", "ctrl", "alt"), without Shift.
    static func ofKey(_ name: String?, writes: Bool, command: [String], shift: Bool, time: Int) -> HandMove? {
        guard let name, !name.isEmpty else { return nil }
        if writes, command.isEmpty { return HandMove(kind: .typed, time: time) }
        let isFunctionKey = name.count <= 3 && name.hasPrefix("f") && Int(name.dropFirst()).map { (1...12).contains($0) } == true
        if !writes, !named.contains(name), !isFunctionKey { return nil }
        return HandMove(kind: .keys, time: time, keys: command + (shift ? ["shift"] : []) + [name])
    }
}

/// Turns what the system tells of the mouse into moves: a button that was let go somewhere else has dragged.
struct HandTeller: Sendable {
    let tell: @Sendable (HandMove) -> Void
    private var from: CGPoint?

    init(tell: @escaping @Sendable (HandMove) -> Void) { self.tell = tell }

    mutating func down(_ at: CGPoint, isRight: Bool, time: Int) {
        from = isRight ? nil : at
        tell(HandMove(kind: isRight ? .rightPress : .press, time: time, at: at))
    }

    mutating func up(_ at: CGPoint, time: Int) {
        if let from, hypot(at.x - from.x, at.y - from.y) > HandMove.dragPoints { tell(HandMove(kind: .drag, time: time, at: from, to: at)) }
        from = nil
    }

    func wheel(_ turns: Int, time: Int) {
        if turns != 0 { tell(HandMove(kind: .scroll, time: time, turns: turns)) }
    }
}
