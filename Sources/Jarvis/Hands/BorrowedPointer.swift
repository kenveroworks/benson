import CoreGraphics

/// The pointer belongs to the user. Benson takes it for a click and puts it back where it was. It stays where Benson left it
/// only while the next step needs it there, or when the user has moved it in the meantime.
struct BorrowedPointer: Sendable {
    /// The pointer goes home once the screen shows what the click did. Where nobody looks, it goes after this many seconds.
    /// Never right after the click: some apps (LibreOffice) ask where the pointer is only when they get round to the click,
    /// and a pointer that is home by then makes a drag of it.
    static let latest = 1.5

    private var home: CGPoint?
    private var left = CGPoint.zero
    private var turn = 0
    /// False while it has to stay where Benson left it.
    private var mayGo = false

    /// Benson is about to move it. `now`: where it is. Still at the place where Benson left it, it goes back to the place
    /// before that.
    mutating func take(now: CGPoint) {
        turn += 1
        mayGo = false
        if home == nil || !Self.isSame(now, left) { home = now }
    }

    /// Benson has done its step at `point`. The number is for `giveBack`. `stays`: what is under it only shows while it is there.
    mutating func leave(at point: CGPoint, stays: Bool = false) -> Int {
        left = point
        mayGo = !stays
        return turn
    }

    /// Where it goes now. Nil when Benson has taken it again, or the user has it.
    mutating func giveBack(_ number: Int, now: CGPoint) -> CGPoint? {
        guard number == turn, let home else { return nil }
        self.home = nil
        return Self.isSame(now, left) ? home : nil
    }

    /// The screen has come to rest after Benson's last step.
    mutating func giveBack(now: CGPoint) -> CGPoint? { mayGo ? giveBack(turn, now: now) : nil }

    private static func isSame(_ a: CGPoint, _ b: CGPoint) -> Bool { hypot(a.x - b.x, a.y - b.y) < 2 }
}
