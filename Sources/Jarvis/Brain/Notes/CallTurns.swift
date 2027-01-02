import Foundation

enum CallTurn: Sendable { case none, begin, end }

/// When the notes of a call begin and end.
struct CallTurns: Sendable {
    /// Seconds between two looks at whether there is a call, and during one.
    static let look = 4.0, lookDuring = 2.0
    /// A call that is gone for less than this was only interrupted.
    static let hungUp = 8.0
    /// With fewer words than this nobody was reached.
    static let fewestWords = 12

    private var lastSeen: Double?
    /// There were notes of this call. If the user ended them, they do not begin again.
    var hasBegun = false

    var isOn: Bool { lastSeen != nil }

    mutating func forget() { (lastSeen, hasBegun) = (nil, false) }

    mutating func turn(isInCall: Bool, isNoting: Bool, now: Double) -> CallTurn {
        if isInCall {
            lastSeen = now
            if isNoting { hasBegun = true }
            return hasBegun ? .none : .begin
        }
        guard let lastSeen else {
            // Asked for by the user while there was a call that nobody had looked for.
            if isNoting { self.lastSeen = now }
            return .none
        }
        guard now - lastSeen >= Self.hungUp else { return .none }
        forget()
        return isNoting ? .end : .none
    }
}
